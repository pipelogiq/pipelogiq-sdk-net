using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Agent.Configuration;
using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Agent.Services;
using PipelogiqSDK.Api;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.StageHelper;

using System.Net;

namespace PipelogiqSDK.Agent.Handlers;

/// <summary>
/// Built-in handler for the AI agent orchestration stage.
/// Calls the LLM to plan tool calls, then dynamically appends stages to the pipeline.
/// </summary>
public class AgentOrchestratorHandler(
    ILlmPlanner llmPlanner,
    IAgentToolRegistry toolRegistry,
    AgentOptions agentOptions,
    PipelogiqApiClient apiClient,
    IAgentLifecycleObserver? lifecycleObserver = null) : IStageHandler<AgentOrchestratorInput>
{
    private const int RateLimitRetryIntervalSeconds = 120;
    private const int RateLimitMaxRetries = 30;

    /// <inheritdoc />
    public async Task<IStageResult> ExecuteAsync(AgentOrchestratorInput input, IStageContext? context = null)
    {
        _ = apiClient; // Retained constructor parameter for source compatibility; stage append is transactional.
        var pipelineId = context?.PipelineId
            ?? throw new InvalidOperationException("PipelineId is required for agent orchestration.");

        // Store original message and session info in context for all subsequent stages
        SetContextValue(context, AgentConstants.OriginalMessage, input.Message);
        if (input.ReplyTo != null)
            SetContextValue(context, AgentConstants.ReplyTarget, input.ReplyTo);
        SetContextValue(context, AgentConstants.SessionId, input.SessionId ?? string.Empty);
        SetContextValue(context, AgentConstants.UserId, input.UserId ?? string.Empty);
        SetContextValue(context, AgentConstants.ToolResults, new List<AgentToolResult>());
        if (input.Attachments?.Count > 0)
            SetContextValue(context, AgentConstants.Attachments, input.Attachments);
        if (input.RunOverrides != null)
        {
            SetContextValue(context, AgentConstants.RunOverrides, input.RunOverrides);
            SetContextValue(context, AgentConstants.CriticMode, input.RunOverrides.CriticMode);
            context.LogInfo(
                $"Per-pipeline overrides applied [criticMode={input.RunOverrides.CriticMode}]");
        }
        context.LogInfo(
            $"Agent orchestrator started [reactMode={agentOptions.UseReActMode}, requireConfirmation={agentOptions.RequireConfirmationForMutations}, message={input.Message.ToLogPreview(800)}]");

        // ReAct mode: hand off to AgentThinkHandler loop — no upfront planning
        if (agentOptions.UseReActMode)
        {
            SetContextValue(context, AgentConstants.ConversationHistory, new List<AgentConversationTurn>());
            SetContextValue(context, AgentConstants.ThinkStepCount, 0);

            var reactStages = new List<StageInfo>
            {
                new()
                {
                    StageName = "agent:think",
                    StageHandlerName = AgentConstants.ThinkHandlerName,
                    Options = BuildRateLimitRetryOptions(),
                }
            };
            context.LogInfo("ReAct mode enabled. Initial think stage prepared in stage result.");

            var output = AgentUsageContextHelper.BuildStageOutput(
                "ReAct mode: think stage appended. Loop begins.",
                context);
            return StageResult.Success(output, reactStages);
        }

        // Plan-and-execute mode: LLM plans all tool calls upfront
        var tools = toolRegistry.GetAll();
        var ct = (context as IStageExecutionContext)?.CancellationToken ?? default;
        if (await AgentBudgetGuard.IsExceededAsync(context, agentOptions, lifecycleObserver, ct))
            return StageResult.TerminalError("Run budget reached.", "BUDGET_EXCEEDED", [BuildResponderStage()]);
        AgentPlan plan;
        try
        {
            using var _ = AgentLlmRuntime.PushRunOverrides(input.RunOverrides);
            plan = await llmPlanner.PlanAsync(input.Message, tools, agentOptions.SystemPrompt, ct);
        }
        catch (HttpRequestException ex) when (AgentLlmHttpErrorClassifier.IsRateLimit(ex))
        {
            context.LogWarning($"Planner hit rate limit [{ex.Message.ToLogPreview(300)}]");
            return StageResult.RateLimitExceeded(
                $"Anthropic rate limit reached. Retry scheduled in {RateLimitRetryIntervalSeconds} seconds.");
        }
        catch (HttpRequestException ex) when (AgentLlmHttpErrorClassifier.IsInvalidRequest(ex))
        {
            context.LogError($"Planner request was rejected as invalid [{ex.Message.ToLogPreview(400)}]");
            return StageResult.Error(
                AgentUsageContextHelper.BuildStageOutput(ex.Message, context),
                AgentLlmHttpErrorClassifier.InvalidRequestErrorCode);
        }

        AgentUsageContextHelper.RecordLlmCall(context, plan.TokenUsage);

        if (!plan.HasToolCalls)
        {
            if (!string.IsNullOrWhiteSpace(plan.DirectAnswer))
                SetContextValue(context, "agent:directAnswer", plan.DirectAnswer);
            context.LogInfo("Planner returned direct answer. Appending responder only.");

            var responderStages = await AppendStagesAsync(pipelineId, new List<AgentToolCall>(), context, ct: default);
            var output = AgentUsageContextHelper.BuildStageOutput(
                "No tools needed; responder appended.",
                context,
                plan.TokenUsage,
                "plan");
            return StageResult.Success(output, responderStages);
        }

        var readOnlyCalls = plan.ToolCalls.Where(c => !IsToolMutating(c.Tool)).ToList();
        var mutatingCalls = plan.ToolCalls.Where(c => IsToolMutating(c.Tool)).ToList();
        context.LogInfo(
            $"Planner produced tool plan [total={plan.ToolCalls.Count}, readOnly={readOnlyCalls.Count}, mutating={mutatingCalls.Count}]");

        var plannedStages = await AppendStagesAsync(pipelineId, plan.ToolCalls, context, ct);

        var plannedOutput = AgentUsageContextHelper.BuildStageOutput(
            $"Agent plan built: {plan.ToolCalls.Count} tool call(s) appended as stages.",
            context,
            plan.TokenUsage,
            "plan");
        return StageResult.Success(plannedOutput, plannedStages);
    }

    private bool IsToolMutating(string toolName)
    {
        var def = toolRegistry.Find(toolName);
        return def?.IsEffectivelyMutating ?? false;
    }

    /// <summary>Builds stages from an already partitioned legacy plan. Prefer the ordered-plan overload.</summary>
    protected virtual Task<List<StageInfo>> AppendStagesAsync(
        int pipelineId,
        List<AgentToolCall> readOnlyCalls,
        List<AgentToolCall> mutatingCalls,
        IStageContext context,
        CancellationToken ct)
    {
        return AppendStagesAsync(pipelineId, readOnlyCalls.Concat(mutatingCalls).ToList(), context, ct);
    }

    /// <summary>Builds sequential follow-up stages from the supplied plan.</summary>
    protected virtual Task<List<StageInfo>> AppendStagesAsync(
        int pipelineId,
        List<AgentToolCall> allCalls,
        IStageContext context,
        CancellationToken ct)
    {
        var stages = new List<StageInfo>();
        var pending = new List<AgentToolCall>();
        void FlushMutations()
        {
            if (pending.Count == 0) return;
            if (agentOptions.RequireConfirmationForMutations)
                stages.Add(BuildConfirmationStage(new List<AgentToolCall>(pending)));
            stages.AddRange(pending.Select(BuildToolStage));
            pending.Clear();
        }
        foreach (var call in allCalls)
        {
            if (IsToolMutating(call.Tool)) pending.Add(call);
            else
            {
                FlushMutations();
                stages.Add(BuildToolStage(call));
            }
        }
        FlushMutations();
        stages.Add(BuildResponderStage());
        return Task.FromResult(stages);
    }

    private static StageInfo BuildToolStage(AgentToolCall call)
    {
        var input = new AgentToolCallInput
        {
            ToolName = call.Tool,
            Params = call.Params,
            ResultKey = call.EffectiveResultKey,
        };

        return new StageInfo
        {
            StageName = $"agent:tool:{call.Tool}",
            StageHandlerName = AgentConstants.ToolHandlerName,
            Input = input,
        };
    }

    private static StageInfo BuildConfirmationStage(List<AgentToolCall> pendingMutations)
    {
        var input = new AgentConfirmationInput { PendingMutations = pendingMutations };

        return new StageInfo
        {
            StageName = "agent:confirmation",
            StageHandlerName = AgentConstants.ConfirmationHandlerName,
            Input = input,
        };
    }

    private static StageInfo BuildResponderStage()
    {
        return new StageInfo
        {
            StageName = "agent:responder",
            StageHandlerName = AgentConstants.ResponderHandlerName,
            Options = new StageOptions
            {
                RunNextIfFailed = true,
            },
        };
    }

    private static void SetContextValue(IStageContext context, string key, object value)
    {
        context.Payload ??= new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        context.Payload[key] = value;
    }

    private static StageOptions BuildRateLimitRetryOptions() => new()
    {
        RetryInterval = RateLimitRetryIntervalSeconds,
        MaxRetries = RateLimitMaxRetries,
    };

}