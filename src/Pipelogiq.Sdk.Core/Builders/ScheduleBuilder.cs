using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;

namespace PipelogiqSDK.Builders;

/// <summary>
/// Builder for schedules. A schedule is a stored pipeline definition plus a
/// trigger; every firing creates an ordinary pipeline.
/// </summary>
/// <remarks>
/// The stage surface is <see cref="PipelineBuilder"/>'s, so a definition that
/// works as a pipeline works as a schedule. <see cref="ApplyAsync"/> is an
/// idempotent upsert keyed on the name: re-applying an unchanged definition on
/// every deploy neither bumps the version nor moves the next run.
/// </remarks>
public class ScheduleBuilder : BaseBuilder<ScheduleBuilder>
{
    private readonly string _name;
    private readonly PipelineBuilder _definition;

    private ScheduleKind _kind = ScheduleKind.Cron;
    private string? _cronExpression;
    private string _timeZone = "UTC";
    private int? _intervalSeconds;
    private DateTimeOffset? _runAt;
    private OverlapPolicy _overlapPolicy = OverlapPolicy.Skip;
    private CatchupPolicy _catchupPolicy = CatchupPolicy.None;
    private int? _catchupMax;
    private int? _jitterSeconds;

    private ScheduleBuilder(string name, PipelogiqRunnerOptions? options) : base(options)
    {
        _name = name;
        _definition = PipelineBuilder.Create(name, options);
    }

    /// <summary>
    /// Creates a schedule builder. The name is the identity, scoped to the
    /// application and matched case-insensitively.
    /// </summary>
    /// <param name="name">Schedule name.</param>
    /// <param name="options">Optional runner options.</param>
    /// <returns>Configured schedule builder.</returns>
    public static ScheduleBuilder Create(string name, PipelogiqRunnerOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new ScheduleBuilder(name.Trim(), options);
    }

    /// <summary>
    /// Fires on a cron expression.
    /// </summary>
    /// <remarks>
    /// Standard 5-field syntax, plus <c>@every</c>, <c>@hourly</c>, <c>@daily</c>.
    /// Six-field (seconds) expressions are not accepted.
    ///
    /// A local time inside the hour that does not exist on the spring-forward day
    /// is skipped that day; one inside the hour that occurs twice on the
    /// autumn-back day runs twice. Pick a time outside the transition hour, or use
    /// UTC, if neither is acceptable.
    /// </remarks>
    /// <param name="expression">Cron expression.</param>
    /// <param name="timeZone">IANA time zone. Ticks are computed here and stored in UTC.</param>
    /// <returns>Current builder instance.</returns>
    public ScheduleBuilder Cron(string expression, string timeZone = "UTC")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        ArgumentException.ThrowIfNullOrWhiteSpace(timeZone);

        _kind = ScheduleKind.Cron;
        _cronExpression = expression.Trim();
        _timeZone = timeZone.Trim();
        _intervalSeconds = null;
        _runAt = null;
        return this;
    }

    /// <summary>
    /// Fires on a fixed interval, measured in wall-clock seconds. The time zone is
    /// not consulted, so a DST transition does not shift it.
    /// </summary>
    /// <param name="interval">Interval between runs. Minimum 10 seconds.</param>
    /// <returns>Current builder instance.</returns>
    public ScheduleBuilder Every(TimeSpan interval)
    {
        var seconds = (int)Math.Round(interval.TotalSeconds);
        if (seconds < 10)
            throw new ArgumentOutOfRangeException(nameof(interval), "The minimum interval is 10 seconds.");

        _kind = ScheduleKind.Interval;
        _intervalSeconds = seconds;
        _cronExpression = null;
        _runAt = null;
        return this;
    }

    /// <summary>
    /// Fires once, then archives itself.
    /// </summary>
    /// <param name="runAt">When to run. Must be in the future.</param>
    /// <returns>Current builder instance.</returns>
    public ScheduleBuilder RunOnceAt(DateTimeOffset runAt)
    {
        _kind = ScheduleKind.Once;
        _runAt = runAt;
        _cronExpression = null;
        _intervalSeconds = null;
        return this;
    }

    /// <summary>
    /// Sets what happens when a tick arrives while a previous run is unfinished.
    /// </summary>
    /// <param name="policy">Overlap policy.</param>
    /// <returns>Current builder instance.</returns>
    public ScheduleBuilder WithOverlapPolicy(OverlapPolicy policy)
    {
        _overlapPolicy = policy;
        return this;
    }

    /// <summary>
    /// Sets what happens to ticks missed while the scheduler was down. Missed
    /// ticks are always recorded, never silently dropped.
    /// </summary>
    /// <param name="policy">Catch-up policy.</param>
    /// <param name="max">How many missed ticks <see cref="CatchupPolicy.All"/> may fire.</param>
    /// <returns>Current builder instance.</returns>
    public ScheduleBuilder Catchup(CatchupPolicy policy, int? max = null)
    {
        if (max is <= 0)
            throw new ArgumentOutOfRangeException(nameof(max), "The catch-up budget must be positive.");

        _catchupPolicy = policy;
        _catchupMax = max;
        return this;
    }

    /// <summary>
    /// Adds a random 0..n offset to the next firing, which spreads schedules that
    /// share an expression. It moves the firing, not the recorded tick, so cron
    /// schedules snap back onto the expression and never drift.
    /// </summary>
    /// <param name="jitter">Maximum offset.</param>
    /// <returns>Current builder instance.</returns>
    public ScheduleBuilder Jitter(TimeSpan jitter)
    {
        var seconds = (int)Math.Round(jitter.TotalSeconds);
        if (seconds < 0)
            throw new ArgumentOutOfRangeException(nameof(jitter), "Jitter must not be negative.");

        _jitterSeconds = seconds;
        return this;
    }

    /// <summary>
    /// Adds an action stage, inferring the handler name from the action type.
    /// </summary>
    /// <typeparam name="TAction">Action handler type.</typeparam>
    /// <param name="stageName">Stage name.</param>
    /// <param name="input">Optional stage input object.</param>
    /// <param name="options">Optional stage options.</param>
    /// <returns>Current builder instance.</returns>
    public ScheduleBuilder WithAction<TAction>(
        string stageName,
        object? input = null,
        StageOptions? options = null) where TAction : class
    {
        _definition.WithAction<TAction>(stageName, input, options);
        return this;
    }

    /// <summary>
    /// Adds an action stage with explicit stage and handler names.
    /// </summary>
    /// <param name="stageName">Stage name.</param>
    /// <param name="stageHandlerName">Registered stage handler name.</param>
    /// <param name="input">Optional stage input object.</param>
    /// <param name="options">Optional stage options.</param>
    /// <returns>Current builder instance.</returns>
    public ScheduleBuilder WithAction(
        string stageName,
        string stageHandlerName,
        object? input = null,
        StageOptions? options = null)
    {
        _definition.WithAction(stageName, stageHandlerName, input, options);
        return this;
    }

    /// <summary>
    /// Adds a keyword to every pipeline this schedule creates.
    /// </summary>
    /// <param name="key">Keyword key.</param>
    /// <param name="value">Keyword value.</param>
    /// <returns>Current builder instance.</returns>
    public new ScheduleBuilder AddKeyword(string key, string value)
    {
        // Deliberately hides the base member: a keyword belongs on the stored
        // definition, which is what each firing creates, not on the upsert
        // envelope.
        _definition.AddKeyword(key, value);
        return this;
    }

    /// <summary>
    /// Adds a context item to every pipeline this schedule creates.
    /// </summary>
    /// <param name="key">Context key.</param>
    /// <param name="value">Context value.</param>
    /// <returns>Current builder instance.</returns>
    public new ScheduleBuilder AddContextItem(string key, object value)
    {
        _definition.AddContextItem(key, value);
        return this;
    }

    /// <summary>
    /// Adds a context item that must be redacted from logs and status responses.
    /// </summary>
    /// <param name="key">Context key.</param>
    /// <param name="value">Context value.</param>
    /// <returns>Current builder instance.</returns>
    public new ScheduleBuilder AddSensitiveContextItem(string key, object value)
    {
        _definition.AddSensitiveContextItem(key, value);
        return this;
    }

    /// <summary>
    /// Overrides the API key for this builder and its definition.
    /// </summary>
    /// <param name="apiKey">API key value.</param>
    /// <returns>Current builder instance.</returns>
    public new ScheduleBuilder SetApiKey(string apiKey)
    {
        base.SetApiKey(apiKey);
        _definition.SetApiKey(apiKey);
        return this;
    }

    /// <summary>
    /// Builds the upsert request without sending it.
    /// </summary>
    /// <returns>The request PUT /schedules/{name} takes.</returns>
    public ScheduleUpsertRequest Build()
    {
        Validate();

        return new ScheduleUpsertRequest
        {
            Kind = _kind.ToString(),
            CronExpression = _cronExpression,
            TimeZone = _timeZone,
            IntervalSeconds = _intervalSeconds,
            RunAt = _runAt,
            OverlapPolicy = _overlapPolicy.ToString(),
            CatchupPolicy = _catchupPolicy.ToString(),
            CatchupMax = _catchupMax,
            JitterSeconds = _jitterSeconds,
            Definition = _definition.Build(),
        };
    }

    /// <summary>
    /// Creates or updates the schedule.
    /// </summary>
    /// <remarks>
    /// Safe to call on every deploy: an unchanged definition neither bumps the
    /// version nor moves the next run.
    /// </remarks>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The stored schedule.</returns>
    public Task<ScheduleResponse> ApplyAsync(CancellationToken ct = default)
    {
        return ApiClient.PutScheduleAsync(_name, Build(), ct);
    }

    private void Validate()
    {
        switch (_kind)
        {
            case ScheduleKind.Cron when string.IsNullOrWhiteSpace(_cronExpression):
                throw new InvalidOperationException("A Cron schedule needs an expression; call Cron().");
            case ScheduleKind.Interval when _intervalSeconds is null:
                throw new InvalidOperationException("An Interval schedule needs an interval; call Every().");
            case ScheduleKind.Once when _runAt is null:
                throw new InvalidOperationException("A Once schedule needs an instant; call RunOnceAt().");
        }
    }
}
