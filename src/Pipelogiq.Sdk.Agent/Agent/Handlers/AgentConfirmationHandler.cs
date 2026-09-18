using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Agent.Services;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.StageHelper;

namespace PipelogiqSDK.Agent.Handlers;

/// <summary>
/// Built-in handler that pauses the pipeline to request user confirmation for mutations.
/// Returns IsWaitingForApproval = true after notification. The server completes or skips
/// this stage when resuming; the following think or planned stages handle the decision.
/// </summary>
public class AgentConfirmationHandler(IAgentNotificationRouter? notificationRouter = null,
    IAgentLifecycleObserver? lifecycleObserver = null) : IStageHandler<AgentConfirmationInput>
{
    /// <inheritdoc />
    public async Task<IStageResult> ExecuteAsync(AgentConfirmationInput input, IStageContext? context = null)
    {
        // The server completes/skips this stage on approval/rejection. A new confirmation
        // never trusts a previous pipeline-wide approval flag.
        if (context == null) return StageResult.InvalidState("Confirmation requires a stage context.");
        context.Payload ??= new(StringComparer.OrdinalIgnoreCase);
        context.Payload[AgentConstants.PendingApprovalMutations] = input.PendingMutations;
        context.Payload[AgentConstants.ApprovalDecisionConsumed] = false;
        var ct = (context as IStageExecutionContext)?.CancellationToken ?? default;

        // First run — send confirmation request to client
        var pipelineId = context?.PipelineId;
        var stageId = context?.StageId;

        var description = BuildMutationDescription(input.PendingMutations);
        context.LogInfo($"Requesting confirmation [mutations={input.PendingMutations.Count}, details={description}]");
        var notification = new AgentNotification
        {
            Type = "confirmation_required",
            Message = $"I am about to make the following changes:\n{description}\n\nDo you want to proceed?",
            ConfirmationStageId = stageId,
            PipelineId = pipelineId,
            Metadata = new Dictionary<string, object?> { ["pendingMutations"] = input.PendingMutations.Count },
        };

        if (notificationRouter == null)
        {
            StorePendingNotification(context, notification);
            context.LogWarning("Confirmation notification router unavailable. Stored pending notification in context.");
            return StageResult.Error("Unable to deliver confirmation request because the notification router is unavailable.");
        }

        var dispatch = await notificationRouter.NotifyAsync(context, notification, ct);
        if (!dispatch.Delivered)
        {
            StorePendingNotification(context, notification);
            context.LogWarning($"Confirmation delivery failed [{dispatch.FailureReason}]");
            return StageResult.Error($"Unable to deliver confirmation request. {dispatch.FailureReason}");
        }

        if (lifecycleObserver != null)
        {
            try
            {
                await lifecycleObserver.OnApprovalRequestedAsync(new AgentApprovalLifecycleEvent
                {
                    StageId = stageId?.ToString() ?? string.Empty,
                    SessionId = context.TryGetValue<string>(AgentConstants.SessionId),
                    Description = description,
                }, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* Observer failures cannot change approval state. */ }
        }

        // One event per successfully delivered request attempt; delivery can be retried.
        // Return waiting state — pipeline pauses here
        context.LogInfo($"Confirmation delivered via channel '{dispatch.Channel}'. Waiting for approval.");
        return new StageResultDto
        {
            Result = "Waiting for user confirmation.",
            IsSuccess = true,
            IsWaitingForApproval = true,
        };
    }

    private static void StorePendingNotification(IStageContext? context, AgentNotification notification)
    {
        if (context == null)
            return;

        context.Payload ??= new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        context.Payload[AgentConstants.PendingNotification] = notification;
    }

    private static string BuildMutationDescription(List<AgentToolCall> mutations) =>
        string.Join("\n", mutations.Select((m, i) =>
        {
            var paramStr = string.Join(", ", m.Params.Select(kv => $"{kv.Key}={kv.Value}"));
            return $"{i + 1}. {m.Tool}({paramStr})";
        }));
}