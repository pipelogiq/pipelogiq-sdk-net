using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Agent.Configuration;
using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Agent.Services;
using PipelogiqSDK.StageHelper;

namespace PipelogiqSDK.Agent.Handlers;

/// <summary>
/// Built-in handler that synthesizes the final response and notifies the client.
/// </summary>
public class AgentResponderHandler(
    ILlmPlanner llmPlanner,
    IAgentNotificationRouter? notificationRouter = null,
    IAgentSessionStore? sessionStore = null,
    IAgentLifecycleObserver? lifecycleObserver = null,
    AgentOptions? agentOptions = null) : IStageHandler
{
    /// <inheritdoc />
    public async Task<IStageResult> ExecuteAsync(IStageContext? context = null)
    {
        var ct = (context as IStageExecutionContext)?.CancellationToken ?? default;
        var originalMessage = context.TryGetValue<string>(AgentConstants.OriginalMessage) ?? string.Empty;

        await AgentBudgetGuard.IsExceededAsync(context, agentOptions, lifecycleObserver, ct);

        // Check if there's a direct answer (no tool calls needed or rejection message)
        var directAnswer = context.TryGetValue<string>("agent:directAnswer");
        string responseText;
        AgentLlmUsage? synthUsage = null;
        if (!string.IsNullOrWhiteSpace(directAnswer))
        {
            responseText = directAnswer;
            context.LogInfo($"Responder using direct answer [{responseText.ToLogPreview(800)}]");
        }
        else
        {
            // Synthesize response from tool results
            var toolResults = context.TryGetValue<List<AgentToolResult>>(AgentConstants.ToolResults)
                              ?? new List<AgentToolResult>();

            context.LogInfo($"Responder synthesizing final message from {toolResults.Count} tool result(s).");
            if (toolResults.Count > 0)
            {
                using var _ = AgentLlmRuntime.PushRunOverrides(AgentLlmRuntime.GetRunOverrides(context));
                var synthResult = await llmPlanner.SynthesizeAsync(originalMessage, toolResults, ct);
                responseText = synthResult.Text;
                synthUsage = synthResult.TokenUsage;
                AgentUsageContextHelper.RecordLlmCall(context, synthUsage);
            }
            else
            {
                responseText = "The request has been processed.";
            }
        }

        StoreFallbackResponse(context, responseText); // Always retain a machine-readable final answer.
        var result = await SendOrFallbackAsync(context, responseText);
        var output = AgentUsageContextHelper.BuildStageOutput(
            result.Result,
            context,
            synthUsage,
            synthUsage != null ? "synthesize" : null);
        result.Result = output;

        // Save conversation history for multi-turn continuity.
        // The next user message from the same session will load this history
        // and the agent will understand the context without starting over.
        await SaveSessionHistoryAsync(context, originalMessage, responseText);

        // Emit session-completed lifecycle event
        if (lifecycleObserver != null)
        {
            try
            {
                var toolResults = context.TryGetValue<List<AgentToolResult>>(AgentConstants.ToolResults);
                var costUsd = (decimal?)context.TryGetValue<decimal>(AgentConstants.SessionEstimatedCostUsd);
                await lifecycleObserver.OnSessionCompletedAsync(new AgentSessionLifecycleEvent
                {
                    SessionId = context.TryGetValue<string>(AgentConstants.SessionId),
                    OriginalMessage = originalMessage,
                    FinalResponse = responseText.Length > 500 ? responseText[..500] + "…" : responseText,
                    ToolCallCount = toolResults?.Count ?? 0,
                    EstimatedCostUsd = costUsd,
                }, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                // Observer errors are intentionally swallowed — they must never affect agent flow
            }
        }

        // The think handler marks unrecoverable runs (tool loop, budget exceeded). The user
        // still gets the prepared apology above, but the stage must report a classified
        // terminal failure so retries do not repeat a run that cannot succeed.
        if (context.TryGetValue<bool>(AgentConstants.TerminalFailure))
        {
            var failureCode = context.TryGetValue<string>(AgentConstants.TerminalFailureCode);
            if (string.IsNullOrWhiteSpace(failureCode))
                failureCode = "AGENT_TERMINAL_FAILURE";

            context.LogWarning($"Agent run ended in a terminal failure [code={failureCode}]");
            var terminal = StageResult.TerminalError(result.Result ?? responseText, failureCode);
            return terminal;
        }

        return result;
    }

    private async Task SaveSessionHistoryAsync(IStageContext? context, string originalMessage, string finalResponse)
    {
        if (sessionStore == null) return;

        var sessionId = context.TryGetValue<string>(AgentConstants.SessionId);
        if (string.IsNullOrEmpty(sessionId)) return;

        // Keep history for cross-pipeline continuity. Explicit ClearAsync starts a new topic;
        // expiry is measured from the last save, not the last read.
        var history = context.TryGetValue<List<AgentConversationTurn>>(AgentConstants.ConversationHistory)
                      ?? new List<AgentConversationTurn>();

        var toSave = new List<AgentConversationTurn>();

        // If history doesn't start with user_message turns, this was a fresh pipeline —
        // wrap the think-loop turns with proper user_message / assistant_response bookends.
        if (history.Count == 0 || history[0].Type != "user_message")
            toSave.Add(new AgentConversationTurn { Type = "user_message", Content = originalMessage });

        toSave.AddRange(history);
        toSave.Add(new AgentConversationTurn { Type = "assistant_response", Content = finalResponse });

        context?.LogInfo(
            $"Persisting agent session history [sessionId={sessionId}, existingTurns={history.Count}, savedTurns={toSave.Count}, historyTypes={string.Join(">", toSave.Select(x => x.Type).TakeLast(8))}]");
        await sessionStore.SaveAsync(sessionId, toSave, (context as IStageExecutionContext)?.CancellationToken ?? default);
        context?.LogInfo($"Agent session history persisted [sessionId={sessionId}]");
    }

    private async Task<IStageResult> SendOrFallbackAsync(IStageContext? context, string message)
    {
        if (notificationRouter == null)
        {
            StoreFallbackResponse(context, message);
            context.LogWarning("Notification router unavailable. Final response stored in context.");
            return StageResult.Success(
                $"Notification router unavailable. Final response stored in context key '{AgentConstants.FinalResponse}'.");
        }

        var dispatch = await notificationRouter.NotifyAsync(context, new AgentNotification
        {
            Type = "response",
            Message = message,
            PipelineId = context?.PipelineId,
        }, (context as IStageExecutionContext)?.CancellationToken ?? default);

        if (dispatch.Delivered)
        {
            context.LogInfo($"Final response delivered via channel '{dispatch.Channel}'.");
            return StageResult.Success($"Response sent via channel '{dispatch.Channel}'.");
        }

        StoreFallbackResponse(context, message);
        context.LogWarning($"Notification delivery failed [{dispatch.FailureReason}]. Final response stored in context.");
        return StageResult.Success(
            $"Notification delivery failed ({dispatch.FailureReason}). Final response stored in context key '{AgentConstants.FinalResponse}'.");
    }

    private static void StoreFallbackResponse(IStageContext? context, string response)
    {
        if (context == null)
            return;

        context.Payload ??= new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        context.Payload[AgentConstants.FinalResponse] = response;
    }
}