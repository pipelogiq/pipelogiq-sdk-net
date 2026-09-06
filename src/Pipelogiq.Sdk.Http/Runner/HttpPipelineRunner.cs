using System.Net;
using Microsoft.Extensions.Logging;
using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.Execution;
using PipelogiqSDK.StageHelper;

namespace PipelogiqSDK.Http.Runner;

/// <summary>
/// Worker runtime that speaks only HTTP: it pulls stage jobs, holds a lease
/// while the handler runs, reports the result, and acknowledges the job.
/// </summary>
/// <remarks>
/// It exists for a process that cannot take a broker dependency. Handlers are
/// identical to the AMQP runner's, the registration surface is the same
/// <c>RegisterHandler</c>, and execution goes through the same
/// <see cref="StageExecutor"/> — only the transport differs.
///
/// Prefer the AMQP runner when the dependency is acceptable. A pull is a poll: a
/// 20-second long poll sees a new job within a few hundred milliseconds, while
/// an AMQP consumer is pushed the delivery immediately.
///
/// The protocol is specified in the server repository's docs/http-workers.md.
/// </remarks>
public class HttpPipelineRunner
{
    private const int LongPollSeconds = 20;
    private static readonly TimeSpan BootstrapRetryDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ThrottleBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LeaseRenewRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ResultRetryDelay = TimeSpan.FromSeconds(2);

    private readonly PipelogiqApiClient _apiClient;
    private readonly PipelogiqRunnerOptions _runnerOptions;
    private readonly ILogger<HttpPipelineRunner> _logger;
    private readonly StageExecutor _stageExecutor;

    private readonly Dictionary<string, Type> _handlerTypes = new();
    private readonly Dictionary<string, IStageHandler> _handlerInstances = new();

    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private long _inFlightJobs;
    private long _jobsProcessed;
    private long _jobsFailed;

    private WorkerBootstrapResponse? _bootstrap;
    private string? _workerId;
    private string? _workerSessionToken;

    /// <summary>
    /// Initializes the HTTP runner.
    /// </summary>
    /// <param name="apiClient">Pipelogiq API client.</param>
    /// <param name="runnerOptions">Runner options.</param>
    /// <param name="logger">Logger instance.</param>
    /// <param name="stageExecutor">Stage executor, shared with the AMQP runner.</param>
    public HttpPipelineRunner(
        PipelogiqApiClient apiClient,
        PipelogiqRunnerOptions runnerOptions,
        ILogger<HttpPipelineRunner> logger,
        StageExecutor stageExecutor)
    {
        _apiClient = apiClient;
        _runnerOptions = runnerOptions;
        _logger = logger;
        _stageExecutor = stageExecutor;
    }

    /// <summary>
    /// Registers a handler instance by handler name.
    /// </summary>
    /// <param name="handlerName">Handler name from stage messages.</param>
    /// <param name="handler">Handler instance.</param>
    public void RegisterHandler(string handlerName, IStageHandler handler)
    {
        _handlerInstances[handlerName] = handler;
    }

    /// <summary>
    /// Registers a handler type by handler name.
    /// </summary>
    /// <param name="handlerName">Handler name from stage messages.</param>
    /// <param name="handlerType">Handler type resolved from the DI container.</param>
    public void RegisterHandler(string handlerName, Type handlerType)
    {
        _handlerTypes[handlerName] = handlerType;
    }

    /// <summary>
    /// Registers a handler type by handler name.
    /// </summary>
    /// <typeparam name="THandler">Handler type resolved from the DI container.</typeparam>
    /// <param name="handlerName">Handler name from stage messages.</param>
    public void RegisterHandler<THandler>(string handlerName) where THandler : class, IStageHandler
    {
        _handlerTypes[handlerName] = typeof(THandler);
    }

    /// <summary>
    /// Runs the worker until cancellation is requested.
    /// </summary>
    /// <param name="stoppingToken">Cancellation token.</param>
    public async Task StartAsync(CancellationToken stoppingToken)
    {
        var handlers = GetRegisteredHandlerNames();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await BootstrapAsync(handlers, stoppingToken);
                var queues = ResolveStageQueues(handlers);

                using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

                var pumps = queues
                    .Select(queue => RunQueuePumpAsync(queue, sessionCts))
                    .ToList();
                pumps.Add(RunHeartbeatLoopAsync(sessionCts.Token));

                // A pump returns only when the session is gone or the worker is
                // stopping; either way the whole session restarts together.
                await Task.WhenAny(pumps);
                sessionCts.Cancel();
                await Task.WhenAll(pumps.Select(AwaitSilently));

                if (stoppingToken.IsCancellationRequested)
                    break;

                _logger.LogWarning("Worker session ended; bootstrapping again.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Worker session failed; retrying in {Delay}.", BootstrapRetryDelay);
                await DelaySilently(BootstrapRetryDelay, stoppingToken);
            }
        }

        await ShutdownAsync();
    }

    private async Task BootstrapAsync(IReadOnlyCollection<string> handlers, CancellationToken stoppingToken)
    {
        var response = await _apiClient.PostWorkerBootstrapAsync(
            new WorkerBootstrapRequest
            {
                WorkerName = _runnerOptions.WorkerName ?? "pipelogiq-http-worker",
                SupportedHandlers = handlers.ToList(),
            },
            stoppingToken);

        _bootstrap = response;
        _workerId = response.WorkerId;
        _workerSessionToken = response.WorkerSessionToken;

        if (string.IsNullOrWhiteSpace(_workerId) || string.IsNullOrWhiteSpace(_workerSessionToken))
            throw new InvalidOperationException("Worker bootstrap returned no session.");

        _logger.LogInformation(
            "HTTP worker bootstrapped as {WorkerId} for application {AppId} with {HandlerCount} handlers.",
            _workerId,
            response.Application.AppId,
            handlers.Count);
    }

    /// <summary>
    /// Builds one queue name per registered handler by substituting into the
    /// pattern the server returned, rather than assuming its shape.
    /// </summary>
    private List<string> ResolveStageQueues(IReadOnlyCollection<string> handlers)
    {
        var pattern = _bootstrap?.Queues.StageNextPattern;
        if (string.IsNullOrWhiteSpace(pattern))
            throw new InvalidOperationException("Worker bootstrap returned no stageNextPattern.");

        var appId = _bootstrap?.Application.AppId;
        if (string.IsNullOrWhiteSpace(appId))
            throw new InvalidOperationException("Worker bootstrap returned no application appId.");

        return handlers
            .Select(handler => pattern
                .Replace("{appId}", appId, StringComparison.Ordinal)
                .Replace("{handler}", handler, StringComparison.Ordinal))
            .ToList();
    }

    private async Task RunQueuePumpAsync(string queue, CancellationTokenSource sessionCts)
    {
        var stoppingToken = sessionCts.Token;
        _logger.LogInformation("Polling {Queue}.", queue);

        while (!stoppingToken.IsCancellationRequested)
        {
            PullJobResponse? job;
            try
            {
                job = await _apiClient.PullJobAsync(queue, LongPollSeconds, _workerSessionToken!, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (IsUnauthorized(ex))
            {
                // The session expired or was revoked. Ending the pump restarts
                // the whole session, which re-bootstraps.
                _logger.LogWarning("Worker session rejected while pulling from {Queue}.", queue);
                sessionCts.Cancel();
                return;
            }
            catch (Exception ex) when (IsThrottled(ex))
            {
                _logger.LogDebug("Gateway is holding too many in-flight messages; backing off.");
                await DelaySilently(ThrottleBackoff, stoppingToken);
                continue;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Pull from {Queue} failed; retrying.", queue);
                await DelaySilently(ThrottleBackoff, stoppingToken);
                continue;
            }

            // 204: the long poll expired with an empty queue, which is the normal
            // idle case. Go straight back into the next poll.
            if (job is null)
                continue;

            await ProcessJobAsync(job, stoppingToken);
        }
    }

    private async Task ProcessJobAsync(PullJobResponse job, CancellationToken stoppingToken)
    {
        var stage = job.Payload;
        if (stage is null || string.IsNullOrWhiteSpace(stage.StageHandlerName))
        {
            _logger.LogWarning("Dropping a delivery with no usable StageNext payload.");
            await AckSilently(job.Token, requeue: false);
            return;
        }

        Interlocked.Increment(ref _inFlightJobs);
        try
        {
            // Never execute on the strength of a delivery alone: a redelivery, a
            // recovered stage, and a second worker all produce the same stageId.
            // The lease is what decides who runs it.
            var lease = await _apiClient.AcquireStageLeaseAsync(
                stage.StageId, stage.ExecutionId!, _workerId!, _workerSessionToken!, stoppingToken);

            if (!lease.Acquired)
            {
                _logger.LogInformation(
                    "Skipping stage {StageId} execution {ExecutionId}: lease denied ({Reason}).",
                    stage.StageId, stage.ExecutionId, lease.Reason ?? "unspecified");
                Interlocked.Increment(ref _jobsProcessed);
                await AckSilently(job.Token, requeue: false);
                return;
            }

            var result = await ExecuteAsync(stage, lease, stoppingToken);
            if (result is null)
            {
                // The lease was lost mid-execution. The server has moved on and
                // would fence the result anyway, so requeue instead of reporting.
                await AckSilently(job.Token, requeue: true);
                Interlocked.Increment(ref _jobsFailed);
                return;
            }

            var reported = await ReportResultAsync(result, lease, stoppingToken);
            if (!reported)
            {
                // The result never reached the queue. Requeue so a new execution
                // picks the stage up; this one's token is now stale.
                await AckSilently(job.Token, requeue: true);
                Interlocked.Increment(ref _jobsFailed);
                return;
            }

            // Ack only after the result was accepted. Acking earlier drops the
            // job while its result is still unqueued.
            await AckSilently(job.Token, requeue: false);

            if (result.IsSuccess)
                Interlocked.Increment(ref _jobsProcessed);
            else
                Interlocked.Increment(ref _jobsFailed);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down before execution finished: give the job back.
            await AckSilently(job.Token, requeue: true);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _jobsFailed);
            _logger.LogError(ex, "Processing failed for stage {StageId}.", stage.StageId);
            await AckSilently(job.Token, requeue: true);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlightJobs);
        }
    }

    /// <summary>
    /// Runs the handler under its timeout and a lease renewal loop. Returns null
    /// when the lease was lost, which means no result should be reported.
    /// </summary>
    private async Task<StageResultDto?> ExecuteAsync(
        StageNextDto stage,
        StageLeaseResponse lease,
        CancellationToken stoppingToken)
    {
        var resultDto = new StageResultDto
        {
            PipelineId = stage.PipelineId,
            StageId = stage.StageId,
            ExecutionId = stage.ExecutionId,
            Attempt = lease.Attempt > 0 ? lease.Attempt : stage.Attempt,
        };

        var logger = new PipelineLogger();
        using var executionCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        if (stage.TimeoutSeconds is > 0)
            executionCts.CancelAfter(TimeSpan.FromSeconds(stage.TimeoutSeconds.Value));

        var leaseLost = new LeaseState();
        using var leaseMonitorCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var leaseMonitor = RenewLeaseAsync(stage, lease, executionCts, leaseLost, leaseMonitorCts.Token);

        try
        {
            var data = BuildExecutionData(stage);
            data.Logger = logger;
            data.CancellationToken = executionCts.Token;

            var stageResult = await _stageExecutor.ExecuteStageHandlerAsync(data);

            resultDto.Result = stageResult.Result;
            resultDto.IsSuccess = stageResult.IsSuccess;
            resultDto.ErrorCode = stageResult.ErrorCode;
            resultDto.Retryable = (stageResult as IClassifiedStageResult)?.Retryable;
            resultDto.ContextItems = stageResult.ContextItems;
            resultDto.NextStageId = stageResult.NextStageId;
            resultDto.RunNextIfCurrentFailed = stageResult.RunNextIfCurrentFailed;
            resultDto.IsWaitingForApproval = stageResult.IsWaitingForApproval;
            resultDto.AppendedStages = stageResult.AppendedStages;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (leaseLost.Lost)
        {
            logger.Warning($"Stage execution cancelled after lease loss [stageId={stage.StageId}]");
        }
        catch (OperationCanceledException)
        {
            resultDto.Result = "Stage handler exceeded its execution timeout.";
            resultDto.IsSuccess = false;
            resultDto.ErrorCode = StageErrorCodes.Timeout;
            resultDto.Retryable = true;
            logger.Error($"Stage execution timed out [stageId={stage.StageId}]");
        }
        catch (TimeoutException)
        {
            resultDto.Result = "Upstream operation timed out.";
            resultDto.IsSuccess = false;
            resultDto.ErrorCode = StageErrorCodes.Timeout;
            resultDto.Retryable = true;
        }
        catch (HttpRequestException)
        {
            resultDto.Result = "Upstream transport request failed.";
            resultDto.IsSuccess = false;
            resultDto.ErrorCode = StageErrorCodes.TransportUnavailable;
            resultDto.Retryable = true;
        }
        catch (IOException)
        {
            resultDto.Result = "Upstream transport became unavailable.";
            resultDto.IsSuccess = false;
            resultDto.ErrorCode = StageErrorCodes.TransportUnavailable;
            resultDto.Retryable = true;
        }
        catch (Exception ex)
        {
            // The message is deliberately generic: an exception message may carry
            // upstream payloads or credentials.
            resultDto.Result = "Stage handler failed with an unclassified exception.";
            resultDto.IsSuccess = false;
            resultDto.ErrorCode = "UNHANDLED_EXCEPTION";
            resultDto.Retryable = false;
            logger.Error(
                $"Stage execution crashed [stageId={stage.StageId}, exceptionType={ex.GetType().Name}]");
        }
        finally
        {
            leaseMonitorCts.Cancel();
            await AwaitSilently(leaseMonitor);
            resultDto.Logs = logger.Logs;
        }

        return leaseLost.Lost ? null : resultDto;
    }

    /// <summary>
    /// Posts the result, retrying while the lease is still valid. A 503 is safe to
    /// retry: the consumer fences duplicates.
    /// </summary>
    private async Task<bool> ReportResultAsync(
        StageResultDto result,
        StageLeaseResponse lease,
        CancellationToken stoppingToken)
    {
        var deadline = lease.LeaseExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(1);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _apiClient.PostStageResultAsync(result, _workerSessionToken!, stoppingToken);
                return true;
            }
            catch (Exception ex) when (IsBadRequest(ex))
            {
                // A malformed result is a bug in this worker; retrying cannot help.
                _logger.LogError(ex, "Stage {StageId} result was rejected as invalid.", result.StageId);
                return false;
            }
            catch (Exception ex) when (IsGone(ex))
            {
                _logger.LogWarning("Stage {StageId} is gone or not ours; dropping the result.", result.StageId);
                return false;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                if (DateTimeOffset.UtcNow >= deadline)
                {
                    _logger.LogWarning(
                        ex, "Stage {StageId} result could not be reported before the lease expired.", result.StageId);
                    return false;
                }

                _logger.LogWarning(ex, "Retrying the result for stage {StageId}.", result.StageId);
                await DelaySilently(ResultRetryDelay, stoppingToken);
            }
        }

        return false;
    }

    private async Task RenewLeaseAsync(
        StageNextDto stage,
        StageLeaseResponse initialLease,
        CancellationTokenSource executionCts,
        LeaseState state,
        CancellationToken stoppingToken)
    {
        var expiresAt = initialLease.LeaseExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(1);

        while (!stoppingToken.IsCancellationRequested)
        {
            // Renew at half the remaining lease, so a single failed renewal still
            // leaves room for another attempt before expiry.
            var delay = (expiresAt - DateTimeOffset.UtcNow) / 2;
            if (delay > TimeSpan.FromSeconds(20)) delay = TimeSpan.FromSeconds(20);
            if (delay < TimeSpan.FromSeconds(1)) delay = TimeSpan.FromSeconds(1);

            try
            {
                await Task.Delay(delay, stoppingToken);
                var renewed = await _apiClient.RenewStageLeaseAsync(
                    stage.StageId, stage.ExecutionId!, _workerId!, _workerSessionToken!, stoppingToken);

                if (!renewed.Acquired)
                {
                    // Renewal refused: stop the handler cooperatively.
                    state.MarkLost();
                    executionCts.Cancel();
                    return;
                }

                expiresAt = renewed.LeaseExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(1);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (DateTimeOffset.UtcNow >= expiresAt)
                {
                    _logger.LogWarning(ex, "Stage {StageId} lease could not be renewed before expiry.", stage.StageId);
                    state.MarkLost();
                    executionCts.Cancel();
                    return;
                }

                await DelaySilently(LeaseRenewRetryDelay, stoppingToken);
            }
        }
    }

    private async Task RunHeartbeatLoopAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, _bootstrap?.Heartbeat.IntervalSec ?? 15));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, stoppingToken);
                await _apiClient.PostWorkerHeartbeatAsync(
                    _workerSessionToken!,
                    new WorkerHeartbeatRequest
                    {
                        WorkerId = _workerId!,
                        State = "ready",
                        UptimeSec = (long)(DateTimeOffset.UtcNow - _startedAt).TotalSeconds,
                        InFlightJobs = Interlocked.Read(ref _inFlightJobs),
                        JobsProcessed = Interlocked.Read(ref _jobsProcessed),
                        JobsFailed = Interlocked.Read(ref _jobsFailed),
                    },
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (IsUnauthorized(ex))
            {
                _logger.LogWarning("Worker session rejected on heartbeat; re-bootstrapping.");
                return;
            }
            catch (Exception ex)
            {
                // A missed heartbeat marks the worker offline in the dashboard but
                // must never stop it processing.
                _logger.LogWarning(ex, "Heartbeat failed.");
            }
        }
    }

    private async Task ShutdownAsync()
    {
        if (string.IsNullOrWhiteSpace(_workerId) || string.IsNullOrWhiteSpace(_workerSessionToken))
            return;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _apiClient.PostWorkerShutdownAsync(
                _workerSessionToken,
                new WorkerShutdownRequest { WorkerId = _workerId, State = "stopped", Message = "worker stopping" },
                cts.Token);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Shutdown notification failed.");
        }
    }

    private async Task AckSilently(string token, bool requeue)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _apiClient.AckJobAsync(token, requeue, cts.Token);
        }
        catch (Exception ex) when (IsGone(ex))
        {
            // The token expired and the sweeper already requeued the message.
            _logger.LogDebug("In-flight token had already expired.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Acknowledging a job failed.");
        }
    }

    private StageExecutionData BuildExecutionData(StageNextDto stage)
    {
        var handlerName = stage.StageHandlerName
            ?? throw new InvalidOperationException("StageHandlerName is required.");

        var data = new StageExecutionData
        {
            JsonInput = stage.Input,
            StageId = stage.StageId,
            PipelineId = stage.PipelineId,
            ExecutionId = stage.ExecutionId,
            Attempt = stage.Attempt,
            IdempotencyKey = stage.IdempotencyKey,
            TimeoutSeconds = stage.TimeoutSeconds,
            Traceparent = stage.Traceparent,
            Tracestate = stage.Tracestate,
            TraceId = stage.TraceId,
            SpanId = stage.SpanId,
            ContextItems = stage.ContextItems,
        };

        if (_handlerInstances.TryGetValue(handlerName, out var instance))
        {
            data.HandlerInstance = instance;
            data.HandlerType = instance.GetType();
            data.InputType = ResolveInputType(instance.GetType());
            return data;
        }

        if (_handlerTypes.TryGetValue(handlerName, out var handlerType))
        {
            data.HandlerType = handlerType;
            data.InputType = ResolveInputType(handlerType);
            return data;
        }

        throw new InvalidOperationException($"Handler '{handlerName}' is not registered.");
    }

    private static Type? ResolveInputType(Type handlerType)
    {
        var interfaceType = handlerType
            .GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IStageHandler<>));

        return interfaceType?.GetGenericArguments().FirstOrDefault();
    }

    private List<string> GetRegisteredHandlerNames()
    {
        var names = _handlerInstances.Keys.Union(_handlerTypes.Keys).ToList();
        if (names.Count == 0)
            throw new InvalidOperationException("No handlers registered for HttpPipelineRunner.");

        return names;
    }

    private static bool IsUnauthorized(Exception ex) => HasStatus(ex, HttpStatusCode.Unauthorized);

    private static bool IsThrottled(Exception ex) => HasStatus(ex, HttpStatusCode.TooManyRequests);

    private static bool IsBadRequest(Exception ex) => HasStatus(ex, HttpStatusCode.BadRequest);

    private static bool IsGone(Exception ex) =>
        HasStatus(ex, HttpStatusCode.NotFound) || HasStatus(ex, HttpStatusCode.Forbidden);

    /// <summary>
    /// Recognises a status code from the message the API client raises, which is
    /// the only place the transport surfaces one.
    /// </summary>
    private static bool HasStatus(Exception ex, HttpStatusCode status)
    {
        if (ex is HttpRequestException http && http.StatusCode == status)
            return true;

        return ex.Message.Contains(((int)status).ToString(), StringComparison.Ordinal)
            && ex.Message.Contains("status", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task AwaitSilently(Task task)
    {
        try
        {
            await task;
        }
        catch
        {
            // The caller has already decided what the outcome is.
        }
    }

    private static async Task DelaySilently(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private sealed class LeaseState
    {
        private int _lost;

        public bool Lost => Volatile.Read(ref _lost) == 1;

        public void MarkLost() => Interlocked.Exchange(ref _lost, 1);
    }
}
