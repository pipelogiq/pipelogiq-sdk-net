using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;

namespace PipelogiqSDK.Api;

/// <summary>
/// Pipelogiq HTTP client for pipelines, logs, and worker endpoints.
/// </summary>
public class PipelogiqApiClient : BaseApiClient
{
    private readonly string? _apiKey;

    /// <summary>
    /// Creates a client over a caller-owned <see cref="HttpClient"/>.
    /// This is the constructor <c>AddPipelogiqCore</c> registers with its HTTP client factory.
    /// </summary>
    /// <param name="httpClient">Transport whose lifetime and default settings remain owned by the caller.</param>
    /// <param name="options">Endpoint, credentials, and per-request timeout.</param>
    public PipelogiqApiClient(HttpClient httpClient, PipelogiqRunnerOptions options)
        : base(httpClient, options.ApiUrl, options.ApiKey, options.ApiTimeout)
    {
        _apiKey = options.ApiKey;
    }

    /// <summary>Creates an owned HTTP client using the endpoint, credentials, timeout, and TLS policy in the options.</summary>
    public PipelogiqApiClient(PipelogiqRunnerOptions options)
        : base(
            options.ApiUrl,
            options.ApiKey,
            allowInsecureServerCertificate: options.AllowInsecureServerCertificate,
            timeout: options.ApiTimeout)
    {
        _apiKey = options.ApiKey;
    }

    /// <summary>
    /// Initializes a client from explicit base URL and API key.
    /// </summary>
    /// <param name="baseUrl">Base API URL.</param>
    /// <param name="apiKey">Optional API key.</param>
    /// <param name="allowInsecureServerCertificate">Allows untrusted server certificates for explicit development configurations.</param>
    public PipelogiqApiClient(
        string baseUrl,
        string? apiKey = null,
        bool allowInsecureServerCertificate = false)
        : base(
            baseUrl,
            apiKey,
            allowInsecureServerCertificate: allowInsecureServerCertificate)
    {
        _apiKey = apiKey;
    }

    internal PipelogiqApiClient(string baseUrl, string? apiKey, HttpMessageHandler handler) : base(baseUrl, apiKey, handler)
    {
        _apiKey = apiKey;
    }

    /// <summary>
    /// Creates a pipeline via API.
    /// </summary>
    /// <param name="pipeline">Pipeline payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Created pipeline response.</returns>
    public Task<PipelineResponse> PostPipelineAsync(PipelineDto pipeline, CancellationToken ct = default)
    {
        var request = PipelineRequestMapper.ToCreateRequest(pipeline, includeApiKey: true);
        request.ApiKey ??= _apiKey;
        return PostAsync<PipelineResponse>("pipelines", request, ct, BuildApiKeyHeaders(request.ApiKey));
    }

    /// <summary>
    /// Creates a pipeline through the fail-safe idempotent endpoint.
    /// </summary>
    /// <param name="pipeline">Pipeline payload with a non-empty idempotency key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The newly created or previously existing pipeline.</returns>
    public async Task<PipelineResponse> PostIdempotentPipelineAsync(
        PipelineDto pipeline,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeline.IdempotencyKey);

        var request = PipelineRequestMapper.ToCreateRequest(pipeline, includeApiKey: false);

        var response = await PostAsync<IdempotentPipelineCreateResponse>(
            "pipelines/idempotent",
            request,
            ct,
            BuildApiKeyHeaders(pipeline.ApiKey));

        if (response.Pipeline == null)
            throw new InvalidOperationException("Idempotent pipeline response is missing the pipeline.");

        response.Pipeline.WasExisting = response.WasExisting || !response.Created;
        response.Pipeline.IdempotencyKey ??= pipeline.IdempotencyKey;
        return response.Pipeline;
    }

    /// <summary>
    /// Sends an event payload via pipeline endpoint.
    /// </summary>
    /// <param name="pipeline">Event payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Created event pipeline response.</returns>
    public Task<PipelineResponse> PostEventAsync(PipelineDto pipeline, CancellationToken ct = default)
    {
        return PostPipelineAsync(pipeline, ct);
    }

    /// <summary>
    /// Sends a log record.
    /// </summary>
    /// <param name="logDto">Log payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Created log payload.</returns>
    public Task<LogDto> PostLogAsync(LogDto logDto, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(logDto);
        var request = new LogDto
        {
            ApiKey = logDto.ApiKey ?? _apiKey!,
            Message = logDto.Message,
            LogLevel = logDto.LogLevel,
            Created = logDto.Created,
            Keywords = logDto.Keywords,
        };
        return PostAsync<LogDto>("logs", request, ct, BuildApiKeyHeaders(request.ApiKey));
    }

    /// <summary>
    /// Bootstraps worker session.
    /// </summary>
    /// <param name="request">Bootstrap request payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Bootstrap response.</returns>
    public Task<WorkerBootstrapResponse> PostWorkerBootstrapAsync(
        WorkerBootstrapRequest request,
        CancellationToken ct = default)
    {
        var apiKey = ResolveApiKey();
        var headers = new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {apiKey}",
            ["X-API-Key"] = apiKey
        };

        return PostAsync<WorkerBootstrapResponse>("workers/bootstrap", request, ct, headers);
    }

    /// <summary>
    /// Sends worker heartbeat.
    /// </summary>
    /// <param name="workerSessionToken">Worker session token.</param>
    /// <param name="request">Heartbeat payload.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task PostWorkerHeartbeatAsync(
        string workerSessionToken,
        WorkerHeartbeatRequest request,
        CancellationToken ct = default)
    {
        return PostAsync("workers/heartbeat", request, ct, BuildSessionHeaders(workerSessionToken));
    }

    /// <summary>
    /// Sends worker event.
    /// </summary>
    /// <param name="workerSessionToken">Worker session token.</param>
    /// <param name="request">Worker event payload.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task PostWorkerEventAsync(
        string workerSessionToken,
        WorkerEventRequest request,
        CancellationToken ct = default)
    {
        return PostAsync("workers/events", request, ct, BuildSessionHeaders(workerSessionToken));
    }

    /// <summary>
    /// Sends worker shutdown event.
    /// </summary>
    /// <param name="workerSessionToken">Worker session token.</param>
    /// <param name="request">Shutdown payload.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task PostWorkerShutdownAsync(
        string workerSessionToken,
        WorkerShutdownRequest request,
        CancellationToken ct = default)
    {
        return PostAsync("workers/shutdown", request, ct, BuildSessionHeaders(workerSessionToken));
    }


    /// <summary>
    /// Appends stages to a running pipeline (used by AI agent orchestrator).
    /// </summary>
    /// <param name="pipelineId">Pipeline identifier.</param>
    /// <param name="request">Stages to append.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Response containing appended stages with assigned IDs.</returns>
    public Task<AppendStagesResponse> AppendAgentStagesAsync(
        int pipelineId,
        AppendStagesRequest request,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pipelineId);
        ArgumentNullException.ThrowIfNull(request);
        return PostAsync<AppendStagesResponse>($"pipelines/{pipelineId}/stages", request, ct);
    }

    /// <summary>
    /// Gets pipeline details including current status, stages, and context items.
    /// </summary>
    /// <param name="pipelineId">Pipeline identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Pipeline detail response.</returns>
    public Task<PipelineResponse> GetPipelineAsync(int pipelineId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pipelineId);
        return GetAsync<PipelineResponse>($"pipelines/{pipelineId}", ct);
    }

    /// <summary>
    /// Looks up a pipeline by idempotency key without placing the key in the request URL.
    /// </summary>
    /// <param name="idempotencyKey">Client-provided pipeline idempotency key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The matching pipeline for the authenticated application.</returns>
    public Task<PipelineResponse> GetPipelineByIdempotencyKeyAsync(
        string idempotencyKey,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        return PostAsync<PipelineResponse>(
            "pipelines/by-idempotency-key",
            new PipelineIdempotencyKeyRequest { IdempotencyKey = idempotencyKey.Trim() },
            ct);
    }

    /// <summary>
    /// Cancels a pipeline owned by the authenticated application.
    /// </summary>
    /// <param name="pipelineId">Pipeline identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task CancelPipelineAsync(int pipelineId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pipelineId);
        return PostAsync($"pipelines/{pipelineId}/cancel", new { }, ct);
    }

    /// <summary>
    /// Atomically claims a dispatched stage execution for this worker.
    /// </summary>
    public Task<StageLeaseResponse> AcquireStageLeaseAsync(
        int stageId,
        string executionId,
        string workerId,
        string workerSessionToken,
        CancellationToken ct = default)
    {
        return PostStageLeaseAsync(
            stageId,
            "acquire",
            executionId,
            workerId,
            workerSessionToken,
            ct);
    }

    /// <summary>
    /// Renews a stage execution lease already owned by this worker.
    /// </summary>
    public Task<StageLeaseResponse> RenewStageLeaseAsync(
        int stageId,
        string executionId,
        string workerId,
        string workerSessionToken,
        CancellationToken ct = default)
    {
        return PostStageLeaseAsync(
            stageId,
            "renew",
            executionId,
            workerId,
            workerSessionToken,
            ct);
    }

    /// <summary>
    /// Resumes a stage that is waiting for external approval.
    /// </summary>
    /// <param name="stageId">Stage identifier to resume.</param>
    /// <param name="approved">Whether the pending action was approved.</param>
    /// <param name="rejectionReason">Optional reason for rejection.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task ResumeStageApprovalAsync(
        int stageId,
        bool approved,
        string? rejectionReason = null,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stageId);
        if (!approved) ArgumentException.ThrowIfNullOrWhiteSpace(rejectionReason);
        var request = new ResumeStageRequest { Approved = approved, RejectionReason = rejectionReason };
        return PostAsync($"stages/{stageId}/resume", request, ct);
    }

    /// <summary>
    /// Pulls the next stage job for a handler queue over HTTP.
    /// </summary>
    /// <remarks>
    /// This is the HTTP alternative to an AMQP consumer. The returned token is an
    /// in-flight handle, not a lease: acquire the stage lease before executing.
    ///
    /// The queue must belong to the authenticated application. Until the token is
    /// acked the message stays unacknowledged on the broker, and the server
    /// requeues it if the token expires.
    /// </remarks>
    /// <param name="queue">StageNext queue name, app_{applicationId}_{handler}_StageNext.</param>
    /// <param name="waitSeconds">Seconds to wait for a message, 0..20. Zero answers immediately.</param>
    /// <param name="workerSessionToken">Worker session token from bootstrap.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The delivery, or null when the queue stayed empty.</returns>
    public async Task<PullJobResponse?> PullJobAsync(
        string queue,
        int waitSeconds,
        string workerSessionToken,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerSessionToken);
        if (waitSeconds is < 0 or > 20)
            throw new ArgumentOutOfRangeException(nameof(waitSeconds), "waitSeconds must be between 0 and 20.");

        // An empty queue answers 204, which deserializes to null rather than
        // being an error: it is the normal case in a polling loop.
        return await PostAsync<PullJobResponse?>(
            "jobs/pull",
            new PullJobRequest { Queue = queue.Trim(), WaitSeconds = waitSeconds },
            ct,
            WorkerSessionHeaders(workerSessionToken),
            additionalTimeout: TimeSpan.FromSeconds(waitSeconds));
    }

    /// <summary>
    /// Acknowledges or requeues a pulled stage job.
    /// </summary>
    /// <remarks>
    /// Ack with <paramref name="requeue"/> false only after
    /// <see cref="PostStageResultAsync"/> returned accepted: acking earlier drops
    /// the job while its result is still unqueued. Requeue when the handler has
    /// not started and will not start.
    /// </remarks>
    /// <param name="token">In-flight token from the pull.</param>
    /// <param name="requeue">True returns the message to the queue.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task AckJobAsync(string token, bool requeue = false, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        return PostAsync("jobs/ack", new AckJobRequest { Token = token, Requeue = requeue }, ct);
    }

    /// <summary>
    /// Reports a stage result over HTTP.
    /// </summary>
    /// <remarks>
    /// The body is the same stage_result message an AMQP worker publishes, so
    /// retry policies, execution-ID fencing, WebSocket updates and metrics behave
    /// identically.
    ///
    /// Acceptance means queued, not applied: a stale, duplicate, or
    /// terminal-stage result is accepted here and discarded by the consumer.
    /// That is what makes retrying a 503 safe.
    /// </remarks>
    /// <param name="result">Stage result, echoing ExecutionId and Attempt from the delivery.</param>
    /// <param name="workerSessionToken">Worker session token from bootstrap.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The acceptance acknowledgement.</returns>
    public Task<StageResultAcceptedResponse> PostStageResultAsync(
        StageResultDto result,
        string workerSessionToken,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(result.StageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(result.ExecutionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerSessionToken);

        return PostAsync<StageResultAcceptedResponse>(
            $"stages/{result.StageId}/result",
            PipelineRequestMapper.NormalizeResult(result),
            ct,
            WorkerSessionHeaders(workerSessionToken));
    }

    private static Dictionary<string, string> WorkerSessionHeaders(string workerSessionToken) =>
        new() { ["X-Worker-Session"] = workerSessionToken };

    /// <summary>
    /// Creates or updates a schedule. The name is the identity, scoped to the
    /// authenticated application and matched case-insensitively.
    /// </summary>
    /// <remarks>
    /// The upsert is safe to run on every deploy: an unchanged body neither bumps
    /// the definition version nor moves the next run.
    /// </remarks>
    /// <param name="name">Application-scoped schedule name.</param>
    /// <param name="request">Trigger, policies, and the pipeline definition.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The stored schedule.</returns>
    public Task<ScheduleResponse> PutScheduleAsync(
        string name,
        ScheduleUpsertRequest request,
        CancellationToken ct = default)
    {
        return PutScheduleAsync(name, request, null, ct);
    }

    internal Task<ScheduleResponse> PutScheduleAsync(string name, ScheduleUpsertRequest request, string? apiKey, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(request);
        var sanitized = new ScheduleUpsertRequest
        {
            Kind = request.Kind,
            CronExpression = request.CronExpression,
            TimeZone = request.TimeZone,
            IntervalSeconds = request.IntervalSeconds,
            RunAt = request.RunAt,
            OverlapPolicy = request.OverlapPolicy,
            CatchupPolicy = request.CatchupPolicy,
            CatchupMax = request.CatchupMax,
            JitterSeconds = request.JitterSeconds,
            Definition = PipelineRequestMapper.SanitizeScheduleDefinition(request.Definition),
        };
        return PutAsync<ScheduleResponse>($"schedules/{Uri.EscapeDataString(name.Trim())}", sanitized, ct, BuildApiKeyHeaders(apiKey));
    }

    /// <summary>
    /// Gets one schedule with its definition, policies, next and last run, and
    /// recent-run health.
    /// </summary>
    /// <param name="name">Application-scoped schedule name.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The stored schedule.</returns>
    public Task<ScheduleResponse> GetScheduleAsync(string name, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return GetAsync<ScheduleResponse>($"schedules/{Uri.EscapeDataString(name.Trim())}", ct);
    }

    /// <summary>
    /// Lists the authenticated application's schedules.
    /// </summary>
    /// <param name="status">Optional lifecycle filter.</param>
    /// <param name="cursor">Optional cursor from a previous page.</param>
    /// <param name="limit">Page size, 1..200.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A page of schedules.</returns>
    public Task<ScheduleListResponse> ListSchedulesAsync(
        ScheduleStatus? status = null,
        string? cursor = null,
        int? limit = null,
        CancellationToken ct = default)
    {
        if (limit is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(limit));
        var query = new List<string>();
        if (status.HasValue && !Enum.IsDefined(status.Value)) throw new ArgumentOutOfRangeException(nameof(status));
        if (status.HasValue)
            query.Add($"status={status.Value}");
        if (!string.IsNullOrWhiteSpace(cursor))
            query.Add($"cursor={Uri.EscapeDataString(cursor.Trim())}");
        if (limit.HasValue)
            query.Add($"limit={limit.Value}");

        var suffix = query.Count == 0 ? string.Empty : "?" + string.Join("&", query);
        return GetAsync<ScheduleListResponse>($"schedules{suffix}", ct);
    }

    /// <summary>
    /// Lists a schedule's run history, newest first.
    /// </summary>
    /// <param name="name">Application-scoped schedule name.</param>
    /// <param name="cursor">Optional cursor from a previous page.</param>
    /// <param name="limit">Page size, 1..200.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A page of runs.</returns>
    public Task<ScheduleRunListResponse> ListScheduleRunsAsync(
        string name,
        string? cursor = null,
        int? limit = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (limit is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(limit));
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(cursor))
            query.Add($"cursor={Uri.EscapeDataString(cursor.Trim())}");
        if (limit.HasValue)
            query.Add($"limit={limit.Value}");

        var suffix = query.Count == 0 ? string.Empty : "?" + string.Join("&", query);
        return GetAsync<ScheduleRunListResponse>(
            $"schedules/{Uri.EscapeDataString(name.Trim())}/runs{suffix}", ct);
    }

    /// <summary>
    /// Pauses a schedule. It stops creating pipelines; the definition and history
    /// are kept.
    /// </summary>
    /// <param name="name">Application-scoped schedule name.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The paused schedule.</returns>
    public Task<ScheduleResponse> PauseScheduleAsync(string name, CancellationToken ct = default)
    {
        return PostScheduleActionAsync(name, "pause", ct);
    }

    /// <summary>
    /// Resumes a schedule, recomputing its next run from now. A schedule paused
    /// for a week does not wake up owing a week of ticks.
    /// </summary>
    /// <param name="name">Application-scoped schedule name.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The resumed schedule.</returns>
    public Task<ScheduleResponse> ResumeScheduleAsync(string name, CancellationToken ct = default)
    {
        return PostScheduleActionAsync(name, "resume", ct);
    }

    /// <summary>
    /// Archives a schedule. Re-applying its definition brings it back Active.
    /// </summary>
    /// <param name="name">Application-scoped schedule name.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The archived schedule.</returns>
    public Task<ScheduleResponse> ArchiveScheduleAsync(string name, CancellationToken ct = default)
    {
        return PostScheduleActionAsync(name, "archive", ct);
    }

    /// <summary>
    /// Runs a schedule immediately.
    /// </summary>
    /// <remarks>
    /// A manual run does not move the schedule's cursor, and overlap and catch-up
    /// policies do not apply to it: it was explicitly asked for.
    /// </remarks>
    /// <param name="name">Application-scoped schedule name.</param>
    /// <param name="input">Optional replacement for the first stage's input.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The created run and its pipeline.</returns>
    public Task<ScheduleTriggerResponse> TriggerScheduleAsync(
        string name,
        object? input = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return PostAsync<ScheduleTriggerResponse>(
            $"schedules/{Uri.EscapeDataString(name.Trim())}/trigger",
            new ScheduleTriggerRequest { Input = input },
            ct);
    }

    private Task<ScheduleResponse> PostScheduleActionAsync(
        string name,
        string action,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return PostAsync<ScheduleResponse>(
            $"schedules/{Uri.EscapeDataString(name.Trim())}/{action}", new { }, ct);
    }

    private string ResolveApiKey()
    {
        var value = _apiKey;
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("API key is required for worker bootstrap.");

        return value;
    }

    private Task<StageLeaseResponse> PostStageLeaseAsync(
        int stageId,
        string operation,
        string executionId,
        string workerId,
        string workerSessionToken,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerSessionToken);

        return PostAsync<StageLeaseResponse>(
            $"stages/{stageId}/lease/{operation}",
            new StageLeaseRequest
            {
                ExecutionId = executionId.Trim(),
                WorkerId = workerId.Trim(),
            },
            ct,
            BuildSessionHeaders(workerSessionToken));
    }

    private IReadOnlyDictionary<string, string>? BuildApiKeyHeaders(string? pipelineApiKey)
    {
        var value = !string.IsNullOrWhiteSpace(pipelineApiKey) ? pipelineApiKey : _apiKey;
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return new Dictionary<string, string>
        {
            ["X-API-Key"] = value
        };
    }

    private static Dictionary<string, string> BuildSessionHeaders(string workerSessionToken)
    {
        if (string.IsNullOrWhiteSpace(workerSessionToken))
            throw new InvalidOperationException("Worker session token is required.");

        return new Dictionary<string, string>
        {
            ["X-Worker-Session"] = workerSessionToken,
            ["Authorization"] = $"Bearer {workerSessionToken}"
        };
    }

}