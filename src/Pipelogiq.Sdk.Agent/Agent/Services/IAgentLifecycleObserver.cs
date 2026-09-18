using PipelogiqSDK.Agent.Models;

namespace PipelogiqSDK.Agent.Services;

/// <summary>
/// Receives lifecycle events from the AI agent pipeline.
/// Register an implementation to build audit logs, dashboards, Slack alerts, or custom metrics.
///
/// All methods have default no-op implementations so you only override what you need.
///
/// Example — audit log observer:
/// <code>
/// public class AuditObserver : IAgentLifecycleObserver
/// {
///     public Task OnToolExecutedAsync(AgentToolLifecycleEvent e, CancellationToken ct)
///     {
///         _logger.LogInformation("Tool {Tool} {Status} in session {Session}",
///             e.ToolName, e.IsSuccess ? "succeeded" : "failed", e.SessionId);
///         return Task.CompletedTask;
///     }
/// }
///
/// // Registration:
/// services.AddPipelogiqAgent(...).AddLifecycleObserver&lt;AuditObserver&gt;(services);
/// </code>
/// </summary>
public interface IAgentLifecycleObserver
{
    /// <summary>
    /// Called after every tool execution (native or HTTP), regardless of success or failure.
    /// </summary>
    Task OnToolExecutedAsync(AgentToolLifecycleEvent e, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>
    /// Called after a human approval notification was successfully delivered. May repeat on stage retries.
    /// Use this to trigger external notifications (email, Slack, PagerDuty).
    /// </summary>
    Task OnApprovalRequestedAsync(AgentApprovalLifecycleEvent e, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>
    /// Called when the responder finished a conversation turn and delivered or stored the response.
    /// This is the right place to persist analytics, billing counters, or completion logs.
    /// </summary>
    Task OnSessionCompletedAsync(AgentSessionLifecycleEvent e, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>
    /// Called once per pipeline run when the configured token or estimated cost limit is reached.
    /// Use this to alert the team or adjust the run budget.
    /// </summary>
    Task OnBudgetWarningAsync(AgentBudgetLifecycleEvent e, CancellationToken ct = default)
        => Task.CompletedTask;
}

/// <summary>Event data for a tool execution.</summary>
public sealed class AgentToolLifecycleEvent
{
    /// <summary>Tool definition name.</summary>
    public required string ToolName { get; init; }
    /// <summary>Whether the tool result succeeded.</summary>
    public required bool IsSuccess { get; init; }
    /// <summary>Effective mutation classification including HTTP method inference.</summary>
    public bool IsMutating { get; init; }
    /// <summary>Optional conversation session identifier.</summary>
    public string? SessionId { get; init; }
    /// <summary>Truncated tool response for diagnostics.</summary>
    public string? ResponseSummary { get; init; }
    /// <summary>HTTP status or a synthesized policy/validation status.</summary>
    public int? HttpStatusCode { get; init; }
    /// <summary>UTC time the event was created.</summary>
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Event data for an approval request.</summary>
public sealed class AgentApprovalLifecycleEvent
{
    /// <summary>Confirmation stage identifier.</summary>
    public required string StageId { get; init; }
    /// <summary>Summary of the proposed mutations.</summary>
    public required string Description { get; init; }
    /// <summary>Optional conversation session identifier.</summary>
    public string? SessionId { get; init; }
    /// <summary>UTC time the event was created.</summary>
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Event data for a completed agent session turn.</summary>
public sealed class AgentSessionLifecycleEvent
{
    /// <summary>Optional conversation session identifier.</summary>
    public string? SessionId { get; init; }
    /// <summary>Message that started this run.</summary>
    public required string OriginalMessage { get; init; }
    /// <summary>Truncated final answer for diagnostics.</summary>
    public required string FinalResponse { get; init; }
    /// <summary>Number of recorded tool results, including denied and failed calls.</summary>
    public int ToolCallCount { get; init; }
    /// <summary>Estimated model cost accumulated during this run.</summary>
    public decimal? EstimatedCostUsd { get; init; }
    /// <summary>UTC time the event was created.</summary>
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Event data for a budget warning.</summary>
public sealed class AgentBudgetLifecycleEvent
{
    /// <summary>Optional conversation session identifier.</summary>
    public string? SessionId { get; init; }
    /// <summary>Estimated USD cost accumulated during this run.</summary>
    public decimal SpentUsd { get; init; }
    /// <summary>Configured per-run cost limit.</summary>
    public decimal? LimitUsd { get; init; }
    /// <summary>Reported input tokens accumulated during this run.</summary>
    public int InputTokensUsed { get; init; }
    /// <summary>Configured per-run input-token limit.</summary>
    public int? InputTokensLimit { get; init; }
    /// <summary>UTC time the event was created.</summary>
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
}