using System.Net;
using System.Text.Json;

using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Agent;
using PipelogiqSDK.Agent.Configuration;
using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Agent.Services;
using PipelogiqSDK.Api;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.StageHelper;

namespace PipelogiqSDK.Agent.Handlers;

/// <summary>
/// Reviews the think handler's pending proposal with a second-model critic.
/// On approve: schedules the originally-planned follow-up stages (tool, confirmation, or responder).
/// On reject: appends a critic_feedback turn to history and loops back to think for another attempt,
/// up to <see cref="AgentCriticOptions.MaxRejectionsPerStep"/> rejections per single proposal.
/// </summary>
public class AgentCriticHandler(
    IAgentCriticResolver criticResolver,
    IAgentToolRegistry toolRegistry,
    AgentOptions agentOptions,
    PipelogiqApiClient apiClient,
    IAgentLifecycleObserver? lifecycleObserver = null) : IStageHandler
{
    private const int RateLimitRetryIntervalSeconds = 120;
    private const int RateLimitMaxRetries = 30;

    /// <inheritdoc />
    public async Task<IStageResult> ExecuteAsync(IStageContext? context = null)
    {
        var pipelineId = context?.PipelineId
            ?? throw new InvalidOperationException("PipelineId is required for AgentCriticHandler.");

        if (await HasFollowUpStagesAsync(pipelineId, context))
        {
            context.LogWarning(
                $"Retry detected — follow-up stages already exist after stage {context.StageId}. Skipping re-execution to prevent duplicates.");
            var output = AgentUsageContextHelper.BuildStageOutput(
                "Critic retry detected — follow-up stages already appended.",
                context);
            return StageResult.Success(output);
        }

        var proposal = context.TryGetValue<AgentThinkDecision>(AgentConstants.PendingProposal);
        if (proposal == null)
        {
            context.LogWarning("Critic invoked but no pending proposal found in context — falling through to think.");
            var appendedStages = await AppendStagesAsync(pipelineId, [BuildThinkStage()]);
            var output = AgentUsageContextHelper.BuildStageOutput(
                "No pending proposal — think re-scheduled.",
                context);
            return StageResult.Success(output, appendedStages);
        }

        var criticMode = AgentCriticRuntime.ResolveMode(context, agentOptions);
        var criticSettings = AgentLlmRuntime.ResolveCriticOptions(context, agentOptions);
        var history = context.TryGetValue<List<AgentConversationTurn>>(AgentConstants.ConversationHistory) ?? new();
        var originalMessage = context.TryGetValue<string>(AgentConstants.OriginalMessage) ?? string.Empty;
        var tools = toolRegistry.GetAll();
        var rejectionCount = context.TryGetValue<int>(AgentConstants.CriticRejectionCount);

        context.LogInfo(
            $"Critic review started [mode={criticMode}, provider={criticSettings.Provider}, model={criticSettings.Model ?? "default"}, action={proposal.Action}, tool={proposal.ToolCall?.Tool ?? "-"}, rejectionsSoFar={rejectionCount}]");

        IAgentCritic critic;
        try
        {
            critic = criticResolver.Resolve(criticSettings.Provider);
        }
        catch (NotSupportedException ex)
        {
            if (!criticSettings.FailOpen) return StopAndRespond(context, "CRITIC_UNAVAILABLE", "The reviewer is unavailable; no proposed action was executed.");
            context.LogWarning($"Critic provider unavailable — approving by default [{ex.Message}]");
            return await ApproveAndScheduleAsync(pipelineId, proposal, context);
        }

        var ct = (context as IStageExecutionContext)?.CancellationToken ?? default;
        if (await AgentBudgetGuard.IsExceededAsync(context, agentOptions, lifecycleObserver, ct))
            return StopAndRespond(context, "BUDGET_EXCEEDED", "The agent stopped because the budget for this run was reached.");

        AgentCriticVerdict verdict;
        try
        {
            verdict = await critic.ReviewAsync(originalMessage, history, proposal, tools, criticSettings, ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            context.LogWarning($"Critic hit rate limit [{ex.Message.ToLogPreview(300)}]");
            return StageResult.RateLimitExceeded(
                $"Critic provider rate limit reached. Retry scheduled in {RateLimitRetryIntervalSeconds} seconds.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            if (!criticSettings.FailOpen) return StopAndRespond(context, "CRITIC_UNAVAILABLE", "The review failed; no proposed action was executed.");
            context.LogWarning($"Critic call failed — approving by default to keep loop moving [{ex.Message.ToLogPreview(400)}]");
            return await ApproveAndScheduleAsync(pipelineId, proposal, context);
        }

        AgentUsageContextHelper.RecordLlmCall(context, verdict.TokenUsage);
        context.LogInfo(
            $"Critic verdict [decision={verdict.Decision}, confidence={verdict.Confidence?.ToString("0.00") ?? "-"}, concerns={verdict.Concerns?.Count ?? 0}, feedback={verdict.Feedback.ToLogPreview(400)}]");

        if (verdict.Decision == AgentCriticDecision.Approve)
            return await ApproveAndScheduleAsync(pipelineId, proposal, context, verdict.TokenUsage);

        var nextRejectionCount = rejectionCount + 1;
        if (nextRejectionCount > criticSettings.MaxRejectionsPerStep)
        {
            if (!criticSettings.FailOpen) return StopAndRespond(context, "CRITIC_REJECTED", "The reviewer rejected the proposal; no proposed action was executed.");
            context.LogWarning(
                $"Critic rejection cap reached [cap={criticSettings.MaxRejectionsPerStep}] — approving proposal to make forward progress.");
            return await ApproveAndScheduleAsync(pipelineId, proposal, context, verdict.TokenUsage);
        }

        return await RejectAndLoopAsync(pipelineId, proposal, verdict, nextRejectionCount, history, context);
    }

    // ── Approve path ─────────────────────────────────────────────────────────

    private async Task<IStageResult> ApproveAndScheduleAsync(
        int pipelineId,
        AgentThinkDecision proposal,
        IStageContext context,
        AgentLlmUsage? reviewUsage = null)
    {
        ClearCriticState(context);

        var history = context.TryGetValue<List<AgentConversationTurn>>(AgentConstants.ConversationHistory) ?? new();

        switch (proposal.Action)
        {
            case AgentThinkAction.CallTool when proposal.ToolCall != null:
                history.Add(new AgentConversationTurn
                {
                    Type = "tool_call",
                    ToolName = proposal.ToolCall.Tool,
                    Content = proposal.RawDecisionJson,
                });
                SetContextValue(context, AgentConstants.ConversationHistory, history);
                var toolStages = await AppendStagesAsync(pipelineId, [BuildToolStage(proposal.ToolCall), BuildThinkStage()]);
                var toolOutput = AgentUsageContextHelper.BuildStageOutput(
                    $"Critic approved — tool '{proposal.ToolCall.Tool}' scheduled.",
                    context,
                    reviewUsage,
                    "critic");
                return StageResult.Success(toolOutput, toolStages);

            case AgentThinkAction.NeedConfirmation when proposal.MutationsToConfirm?.Count > 0:
                SetContextValue(context, AgentConstants.ApprovalDecisionConsumed, false);
                SetContextValue(context, AgentConstants.PendingApprovalMutations, proposal.MutationsToConfirm);
                history.Add(new AgentConversationTurn
                {
                    Type = "confirmation_requested",
                    Content = proposal.RawDecisionJson,
                });
                SetContextValue(context, AgentConstants.ConversationHistory, history);
                var confirmationStages = await AppendStagesAsync(pipelineId, [
                    BuildConfirmationStage(proposal.MutationsToConfirm!),
                    BuildThinkStage(),
                ]);
                var confirmationOutput = AgentUsageContextHelper.BuildStageOutput(
                    $"Critic approved — confirmation scheduled for {proposal.MutationsToConfirm!.Count} mutation(s).",
                    context,
                    reviewUsage,
                    "critic");
                return StageResult.Success(confirmationOutput, confirmationStages);

            default:
                if (!string.IsNullOrWhiteSpace(proposal.FinalAnswer))
                    SetContextValue(context, "agent:directAnswer", proposal.FinalAnswer!);
                var responderStages = await AppendStagesAsync(pipelineId, [BuildResponderStage()]);
                SetContextValue(context, AgentConstants.ResponderAppended, true);
                var responderOutput = AgentUsageContextHelper.BuildStageOutput(
                    "Critic approved — responder scheduled.",
                    context,
                    reviewUsage,
                    "critic");
                return StageResult.Success(responderOutput, responderStages);
        }
    }

    // ── Reject path ──────────────────────────────────────────────────────────

    private async Task<IStageResult> RejectAndLoopAsync(
        int pipelineId,
        AgentThinkDecision proposal,
        AgentCriticVerdict verdict,
        int nextRejectionCount,
        List<AgentConversationTurn> history,
        IStageContext context)
    {
        SetContextValue(context, AgentConstants.CriticRejectionCount, nextRejectionCount);
        SetContextValue(context, AgentConstants.LastCriticFeedback, verdict.Feedback ?? string.Empty);

        // Drop the pending proposal so the think handler does not re-review the same decision
        if (context.Payload != null)
            context.Payload[AgentConstants.PendingProposal] = null!;

        var feedbackBody = BuildCriticFeedbackBody(proposal, verdict);
        history.Add(new AgentConversationTurn
        {
            Type = "critic_feedback",
            Content = feedbackBody,
        });
        SetContextValue(context, AgentConstants.ConversationHistory, history);

        var appendedStages = await AppendStagesAsync(pipelineId, [BuildThinkStage()]);
        var output = AgentUsageContextHelper.BuildStageOutput(
            $"Critic rejected (rejection {nextRejectionCount}) — looping back to think with feedback.",
            context,
            verdict.TokenUsage,
            "critic");
        return StageResult.Success(output, appendedStages);
    }

    private static string BuildCriticFeedbackBody(AgentThinkDecision proposal, AgentCriticVerdict verdict)
    {
        var feedback = JsonSerializer.Serialize(new
        {
            rejectedAction = proposal.Action.ToString(),
            rejectedTool = proposal.ToolCall?.Tool,
            feedback = verdict.Feedback,
            concerns = verdict.Concerns,
            confidence = verdict.Confidence,
            instruction = "A second-model reviewer rejected your previous proposal. Read the feedback and concerns, revise your plan, and emit a new decision. Do not repeat the rejected action without addressing every concern.",
        });
        return feedback;
    }

    // ── Stage builders ───────────────────────────────────────────────────────

    private static StageInfo BuildThinkStage() => new()
    {
        StageName = "agent:think",
        StageHandlerName = AgentConstants.ThinkHandlerName,
        Options = new StageOptions
        {
            RetryInterval = RateLimitRetryIntervalSeconds,
            MaxRetries = RateLimitMaxRetries,
        },
    };

    private static StageInfo BuildToolStage(AgentToolCall call) => new()
    {
        StageName = $"agent:tool:{call.Tool}",
        StageHandlerName = AgentConstants.ToolHandlerName,
        Input = new AgentToolCallInput
        {
            ToolName = call.Tool,
            Params = call.Params,
            ResultKey = call.EffectiveResultKey,
        },
    };

    private static StageInfo BuildConfirmationStage(List<AgentToolCall> mutations) => new()
    {
        StageName = "agent:confirmation",
        StageHandlerName = AgentConstants.ConfirmationHandlerName,
        Input = new AgentConfirmationInput { PendingMutations = mutations },
    };

    private static StageInfo BuildResponderStage() => new()
    {
        StageName = "agent:responder",
        StageHandlerName = AgentConstants.ResponderHandlerName,
        Options = new StageOptions { RunNextIfFailed = true },
    };

    private static IStageResult StopAndRespond(IStageContext context, string code, string message)
    {
        ClearCriticState(context);
        SetContextValue(context, AgentConstants.TerminalFailure, true);
        SetContextValue(context, AgentConstants.TerminalFailureCode, code);
        SetContextValue(context, "agent:directAnswer", message);
        SetContextValue(context, AgentConstants.ResponderAppended, true);
        return StageResult.TerminalError(message, code, [BuildResponderStage()]);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>Appends follow-up stages to the current pipeline. Overridable for tests.</summary>
    protected virtual Task<List<StageInfo>> AppendStagesAsync(int pipelineId, IEnumerable<StageInfo> stages)
    {
        return Task.FromResult(stages.ToList());
    }

    private static void ClearCriticState(IStageContext context)
    {
        if (context.Payload == null) return;
        // Explicit resets also work against older servers that merge context upserts only.
        context.Payload[AgentConstants.PendingProposal] = null!;
        context.Payload[AgentConstants.CriticRejectionCount] = 0;
        context.Payload[AgentConstants.LastCriticFeedback] = string.Empty;
    }

    private static void SetContextValue(IStageContext? context, string key, object value)
    {
        if (context == null) return;
        context.Payload ??= new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        context.Payload[key] = value;
    }

    private async Task<bool> HasFollowUpStagesAsync(int pipelineId, IStageContext? context)
    {
        var currentStageId = context?.StageId;
        if (!currentStageId.HasValue || currentStageId.Value <= 0)
            return false;

        try
        {
            var pipeline = await apiClient.GetPipelineAsync(pipelineId, (context as IStageExecutionContext)?.CancellationToken ?? default);
            return pipeline?.Stages?.Any(s =>
                s.Id > currentStageId.Value &&
                (s.Status is "NotStarted" or "Pending") &&
                (s.Name?.StartsWith("agent:", StringComparison.OrdinalIgnoreCase) ?? false)) ?? false;
        }
        catch (OperationCanceledException) when ((context as IStageExecutionContext)?.CancellationToken.IsCancellationRequested == true) { throw; }
        catch
        {
            return false;
        }
    }
}