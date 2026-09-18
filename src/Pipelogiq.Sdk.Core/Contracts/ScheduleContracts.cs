namespace PipelogiqSDK.Contracts;

/// <summary>
/// How a schedule's ticks are placed on the timeline.
/// </summary>
public enum ScheduleKind
{
    /// <summary>Standard 5-field cron, plus @every, @hourly, @daily descriptors.</summary>
    Cron,

    /// <summary>A fixed number of seconds between runs, minimum 10.</summary>
    Interval,

    /// <summary>A single run at a fixed instant. The schedule archives itself afterwards.</summary>
    Once,
}

/// <summary>
/// What happens when a tick arrives while a previous run is still unfinished.
/// </summary>
public enum OverlapPolicy
{
    /// <summary>Record the tick as skipped and create nothing. The default.</summary>
    Skip,

    /// <summary>
    /// Create the pipeline, with its first stage depending on the last stage of
    /// the pipeline still in flight. The dependency is on that pipeline, not on
    /// the schedule, so several queued runs wait for the same one and then start
    /// together rather than forming a chain.
    /// </summary>
    Queue,

    /// <summary>Cancel the in-flight pipeline, then create the new one.</summary>
    Replace,

    /// <summary>Allow overlapping runs to execute independently.</summary>
    Allow,
}

/// <summary>
/// What happens to ticks missed while the scheduler was down or the schedule was
/// paused. Missed ticks are always recorded, never silently dropped.
/// </summary>
public enum CatchupPolicy
{
    /// <summary>Fire only the latest missed tick. The default.</summary>
    None,

    /// <summary>Fire only the latest missed tick, labelled as a catch-up run.</summary>
    One,

    /// <summary>Fire up to CatchupMax missed ticks, oldest first.</summary>
    All,
}

/// <summary>
/// Schedule lifecycle state.
/// </summary>
public enum ScheduleStatus
{
    /// <summary>Firing.</summary>
    Active,

    /// <summary>Not firing. The definition and history are kept.</summary>
    Paused,

    /// <summary>Terminal. Re-applying the definition brings it back Active.</summary>
    Archived,
}

/// <summary>
/// Body of PUT /schedules/{name}.
/// </summary>
public class ScheduleUpsertRequest
{
    /// <summary>Gets or sets the trigger kind.</summary>
    public string Kind { get; set; } = null!;

    /// <summary>Gets or sets the cron expression, for <see cref="ScheduleKind.Cron"/>.</summary>
    public string? CronExpression { get; set; }

    /// <summary>Gets or sets the IANA time zone. Ticks are computed here and stored in UTC.</summary>
    public string? TimeZone { get; set; }

    /// <summary>Gets or sets the interval in seconds, for <see cref="ScheduleKind.Interval"/>.</summary>
    public int? IntervalSeconds { get; set; }

    /// <summary>Gets or sets the single run instant, for <see cref="ScheduleKind.Once"/>.</summary>
    public DateTimeOffset? RunAt { get; set; }

    /// <summary>Gets or sets the overlap policy.</summary>
    public string? OverlapPolicy { get; set; }

    /// <summary>Gets or sets the catch-up policy.</summary>
    public string? CatchupPolicy { get; set; }

    /// <summary>Gets or sets how many missed ticks <see cref="CatchupPolicy.All"/> may fire.</summary>
    public int? CatchupMax { get; set; }

    /// <summary>Gets or sets a random 0..n second offset applied to the next firing.</summary>
    public int? JitterSeconds { get; set; }

    /// <summary>Gets or sets the pipeline definition each firing creates.</summary>
    public ScheduleDefinition Definition { get; set; } = null!;
}

/// <summary>
/// A stored schedule.
/// </summary>
public class ScheduleResponse
{
    /// <summary>Gets or sets the schedule identifier.</summary>
    public long Id { get; set; }

    /// <summary>Gets or sets the owning application identifier.</summary>
    public int ApplicationId { get; set; }

    /// <summary>Gets or sets the application-scoped name.</summary>
    public string Name { get; set; } = null!;

    /// <summary>Gets or sets the lifecycle state.</summary>
    public string Status { get; set; } = null!;

    /// <summary>Gets or sets the trigger kind.</summary>
    public string Kind { get; set; } = null!;

    /// <summary>Gets or sets the cron expression.</summary>
    public string? CronExpression { get; set; }

    /// <summary>Gets or sets the IANA time zone.</summary>
    public string TimeZone { get; set; } = "UTC";

    /// <summary>Gets or sets the interval in seconds.</summary>
    public int? IntervalSeconds { get; set; }

    /// <summary>Gets or sets the single run instant.</summary>
    public DateTimeOffset? RunAt { get; set; }

    /// <summary>
    /// Gets or sets the version of the stored definition. It moves only when
    /// something that changes behaviour changed, so re-applying an unchanged
    /// schedule on every deploy is a no-op.
    /// </summary>
    public int DefinitionVersion { get; set; }

    /// <summary>The stored business definition. Sensitive values are returned as [REDACTED].</summary>
    public ScheduleDefinition? Definition { get; set; }

    /// <summary>Gets or sets the overlap policy.</summary>
    public string OverlapPolicy { get; set; } = null!;

    /// <summary>Gets or sets the catch-up policy.</summary>
    public string CatchupPolicy { get; set; } = null!;

    /// <summary>Gets or sets the catch-up budget.</summary>
    public int CatchupMax { get; set; }

    /// <summary>Gets or sets the jitter window in seconds.</summary>
    public int JitterSeconds { get; set; }

    /// <summary>Gets or sets the next planned run.</summary>
    public DateTimeOffset? NextRunAt { get; set; }

    /// <summary>Gets or sets the last run instant.</summary>
    public DateTimeOffset? LastRunAt { get; set; }

    /// <summary>Gets or sets the last run outcome.</summary>
    public string? LastRunStatus { get; set; }

    /// <summary>Gets or sets who registered the schedule.</summary>
    public string? CreatedBy { get; set; }

    /// <summary>Gets or sets when the schedule was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets when the schedule was last changed.</summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Gets or sets the recent-run health summary.</summary>
    public ScheduleHealth? Health { get; set; }
}

/// <summary>
/// Summary of a schedule's recent runs.
/// </summary>
public class ScheduleHealth
{
    /// <summary>Gets or sets how many recent runs the summary covers.</summary>
    public int RecentRuns { get; set; }

    /// <summary>Gets or sets how many of them failed.</summary>
    public int RecentFailed { get; set; }

    /// <summary>Gets or sets how many of them were skipped.</summary>
    public int RecentSkipped { get; set; }

    /// <summary>Gets or sets the recent outcomes, newest first.</summary>
    public List<string> Outcomes { get; set; } = new();

    /// <summary>Gets or sets the most recent lag between the planned tick and the firing.</summary>
    public double? LagSeconds { get; set; }
}

/// <summary>
/// One entry in a schedule's run history.
/// </summary>
public class ScheduleRunResponse
{
    /// <summary>Gets or sets the run identifier.</summary>
    public long Id { get; set; }

    /// <summary>Gets or sets the owning schedule identifier.</summary>
    public long ScheduleId { get; set; }

    /// <summary>Gets or sets the planned tick.</summary>
    public DateTimeOffset ScheduledFor { get; set; }

    /// <summary>Gets or sets when the run actually fired.</summary>
    public DateTimeOffset FiredAt { get; set; }

    /// <summary>Gets or sets what triggered the run.</summary>
    public string Trigger { get; set; } = null!;

    /// <summary>Gets or sets the outcome: Created, Skipped, or Failed.</summary>
    public string Outcome { get; set; } = null!;

    /// <summary>Gets or sets why a Skipped run was skipped.</summary>
    public string? SkipReason { get; set; }

    /// <summary>Gets or sets the pipeline this run created, when it created one.</summary>
    public int? PipelineId { get; set; }

    /// <summary>Gets or sets the definition version this run used.</summary>
    public int DefinitionVersion { get; set; }

    /// <summary>The stored business definition. Sensitive values are returned as [REDACTED].</summary>
    public ScheduleDefinition? Definition { get; set; }

    /// <summary>Gets or sets the cause of a Failed run. The schedule keeps ticking.</summary>
    public string? Error { get; set; }

    /// <summary>Gets or sets FiredAt minus ScheduledFor.</summary>
    public double LagSeconds { get; set; }

    /// <summary>Gets or sets the created pipeline's status.</summary>
    public string? PipelineStatus { get; set; }

    /// <summary>Gets or sets when the created pipeline finished.</summary>
    public DateTimeOffset? PipelineFinishedAt { get; set; }
}

/// <summary>
/// A page of schedules.
/// </summary>
public class ScheduleListResponse
{
    /// <summary>Gets or sets the schedules on this page.</summary>
    public List<ScheduleResponse> Schedules { get; set; } = new();

    /// <summary>Gets or sets the cursor for the next page, when there is one.</summary>
    public string? NextCursor { get; set; }
}

/// <summary>
/// A page of run history.
/// </summary>
public class ScheduleRunListResponse
{
    /// <summary>Gets or sets the runs on this page, newest first.</summary>
    public List<ScheduleRunResponse> Runs { get; set; } = new();

    /// <summary>Gets or sets the cursor for the next page, when there is one.</summary>
    public string? NextCursor { get; set; }
}

/// <summary>
/// Body of POST /schedules/{name}/trigger.
/// </summary>
public class ScheduleTriggerRequest
{
    /// <summary>Gets or sets an optional replacement for the first stage's input.</summary>
    public object? Input { get; set; }
}

/// <summary>
/// Result of a manual trigger.
/// </summary>
public class ScheduleTriggerResponse
{
    /// <summary>Gets or sets the created run identifier.</summary>
    public long RunId { get; set; }

    /// <summary>Gets or sets the created pipeline identifier.</summary>
    public int PipelineId { get; set; }

    /// <summary>Gets or sets the trigger label, always Manual.</summary>
    public string Trigger { get; set; } = null!;
}