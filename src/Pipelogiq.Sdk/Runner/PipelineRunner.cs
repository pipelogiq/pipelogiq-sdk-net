using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Constants;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.Execution;
using PipelogiqSDK.StageHelper;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
namespace PipelogiqSDK.Runner;

/// <summary>
/// Worker runtime that consumes stage messages, executes handlers, and publishes results.
/// </summary>
public class PipelineRunner
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LeaseRenewRetryDelay = TimeSpan.FromSeconds(2);
    private readonly ILogger<PipelineRunner> _logger;
    private readonly PipelogiqApiClient _apiClient;
    private readonly PipelogiqRunnerOptions _runnerOptions;
    private readonly StageExecutor _stageExecutor;
    private readonly SemaphoreSlim _publishLock = new(1, 1);
    private readonly SemaphoreSlim _workerEventFlushLock = new(1, 1);
    private readonly object _stateSync = new();

    private readonly Dictionary<string, Type> _handlerTypes = new();
    private readonly Dictionary<string, object> _handlerInstances = new();
    private readonly List<IModel> _consumerChannels = new();
    private readonly List<(IModel Channel, string ConsumerTag)> _activeConsumers = new();
    private readonly ConcurrentQueue<WorkerEventItem> _pendingWorkerEvents = new();
    private readonly object _queueStatusSync = new();
    private readonly HashSet<string> _activeStageNextQueues = new(StringComparer.Ordinal);
    private readonly HashSet<string> _missingStageNextQueues = new(StringComparer.Ordinal);

    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly Process _process = Process.GetCurrentProcess();

    private IConnection? _connection;
    private IModel? _publishChannel;
    private WorkerBootstrapResponse? _bootstrap;
    private string? _workerId;
    private string? _workerSessionToken;
    private IReadOnlyList<string> _stageNextQueues = Array.Empty<string>();
    private string _stageResultQueue = PipelineChannels.StageResult;
    private string _stageSetStatusQueue = PipelineChannels.StageSetStatus;
    private DateTimeOffset _lastCpuSampleAt = DateTimeOffset.UtcNow;
    private TimeSpan _lastCpuTotal = TimeSpan.Zero;
    private string _workerState = WorkerStates.Starting;
    private string? _lastError;
    private string? _statusMessage;
    private volatile bool _sessionInvalid;

    private long _inFlightJobs;
    private long _jobsProcessed;
    private long _jobsFailed;
    private int _running;
    private SemaphoreSlim _executionSlots = null!;
    private CancellationToken _shutdownToken;
    private readonly ConcurrentQueue<(IModel Channel, string Queue)> _cancelledConsumers = new();

    /// <summary>
    /// Initializes runner instance.
    /// </summary>
    /// <param name="apiClient">Pipelogiq API client.</param>
    /// <param name="runnerOptions">Runner options.</param>
    /// <param name="logger">Logger instance.</param>
    /// <param name="stageExecutor">Stage executor.</param>
    public PipelineRunner(
        PipelogiqApiClient apiClient,
        PipelogiqRunnerOptions runnerOptions,
        ILogger<PipelineRunner> logger,
        StageExecutor stageExecutor)
    {
        _apiClient = apiClient;
        _runnerOptions = runnerOptions;
        _logger = logger;
        _stageExecutor = stageExecutor;
    }

    /// <summary>
    /// Registers handler instance by handler name.
    /// </summary>
    /// <param name="handlerName">Handler name from stage messages.</param>
    /// <param name="handler">Handler instance.</param>
    public void RegisterHandler(string handlerName, IStageHandler handler)
    {
        if (Volatile.Read(ref _running) != 0) throw new InvalidOperationException("Register handlers before starting the worker.");
        ArgumentNullException.ThrowIfNull(handler);
        WorkerRuntime.ValidateHandler(handlerName, handler.GetType());
        _handlerTypes.Remove(handlerName);
        _handlerInstances[handlerName] = handler;
    }

    /// <summary>Registers a typed handler instance. The caller owns its lifetime.</summary>
    public void RegisterHandler<TInput>(string handlerName, IStageHandler<TInput> handler) where TInput : class
    {
        if (Volatile.Read(ref _running) != 0) throw new InvalidOperationException("Register handlers before starting the worker.");
        ArgumentNullException.ThrowIfNull(handler);
        WorkerRuntime.ValidateHandler(handlerName, handler.GetType());
        _handlerTypes.Remove(handlerName);
        _handlerInstances[handlerName] = handler;
    }

    /// <summary>
    /// Registers handler type by handler name.
    /// </summary>
    /// <param name="handlerName">Handler name from stage messages.</param>
    /// <param name="handlerType">Handler type resolved from DI container.</param>
    public void RegisterHandler(string handlerName, Type handlerType)
    {
        if (Volatile.Read(ref _running) != 0) throw new InvalidOperationException("Register handlers before starting the worker.");
        WorkerRuntime.ValidateHandler(handlerName, handlerType);
        _handlerInstances.Remove(handlerName);
        _handlerTypes[handlerName] = handlerType;
    }

    /// <summary>
    /// Registers handler type by handler name.
    /// </summary>
    /// <typeparam name="THandler">Handler type resolved from DI container.</typeparam>
    /// <param name="handlerName">Handler name from stage messages.</param>
    public void RegisterHandler<THandler>(string handlerName) where THandler : class
    {
        RegisterHandler(handlerName, typeof(THandler));
    }

    /// <summary>
    /// Starts worker lifecycle loop until cancellation is requested.
    /// </summary>
    /// <param name="stoppingToken">Cancellation token.</param>
    public async Task StartAsync(CancellationToken stoppingToken)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
            throw new InvalidOperationException("The worker is already running.");
        _executionSlots = new SemaphoreSlim(_runnerOptions.MaxConcurrency, _runnerOptions.MaxConcurrency);
        try { await RunAsync(stoppingToken); }
        finally { Volatile.Write(ref _running, 0); }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        _shutdownToken = stoppingToken;
        IReadOnlyCollection<string> supportedHandlers;
        try
        {
            supportedHandlers = GetRegisteredHandlerNames();
        }
        catch (Exception ex)
        {
            SetState(WorkerStates.Error, "Worker startup failed before bootstrap.", ex.Message);
            _logger.LogError(ex, "Worker startup failed before bootstrap.");
            throw;
        }

        _process.Refresh();
        _lastCpuSampleAt = DateTimeOffset.UtcNow;
        _lastCpuTotal = _process.TotalProcessorTime;
        SetState(WorkerStates.Starting, "Worker starting.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await BootstrapWorkerAsync(supportedHandlers, stoppingToken);
                _sessionInvalid = false;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                SetState(WorkerStates.Error, "Worker bootstrap failed.", ex.Message);
                EnqueueWorkerEvent(
                    "ERROR",
                    "worker.bootstrap_failed",
                    "Worker bootstrap failed.",
                    new Dictionary<string, object?>
                    {
                        ["error"] = ex.Message,
                        ["retryDelaySec"] = (int)RetryDelay.TotalSeconds,
                    });
                _logger.LogWarning(ex, "Worker bootstrap failed. Retrying in {RetryDelay}.", RetryDelay);
                await DelayBeforeRetry(stoppingToken);
                continue;
            }

            using var sessionCts = new CancellationTokenSource();
            using var intakeCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, sessionCts.Token);
            var sessionToken = sessionCts.Token;
            var intakeToken = intakeCts.Token;
            var heartbeatTask = RunHeartbeatLoopAsync(sessionToken);

            try
            {
                while (!intakeToken.IsCancellationRequested && !_sessionInvalid)
                {
                    try
                    {
                        if (ConnectAndSubscribe(sessionToken))
                        {
                            SetReadyStateForCurrentConnection();
                            await WaitForReconnectSignalAsync(intakeToken, sessionToken);
                        }
                    }
                    catch (OperationCanceledException) when (intakeToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (WorkerConfigurationException ex)
                    {
                        SetState(WorkerStates.Degraded, "Worker configuration is invalid.", ex.Message);
                        EnqueueWorkerEvent(
                            "WARN",
                            "worker.configuration_invalid",
                            "Worker configuration is invalid.",
                            new Dictionary<string, object?>
                            {
                                ["error"] = ex.Message,
                                ["retryDelaySec"] = (int)RetryDelay.TotalSeconds,
                            });
                        _logger.LogWarning(ex, "Worker configuration error. Retrying in {RetryDelay}.", RetryDelay);
                    }
                    catch (OperationInterruptedException ex) when (IsPreconditionFailed(ex))
                    {
                        var reason = ex.ShutdownReason?.ReplyText ?? ex.Message;
                        SetState(WorkerStates.Degraded, "RabbitMQ queue configuration mismatch.", reason);
                        EnqueueWorkerEvent(
                            "WARN",
                            "worker.queue_mismatch",
                            "RabbitMQ queue configuration mismatch.",
                            new Dictionary<string, object?>
                            {
                                ["error"] = reason,
                                ["replyCode"] = ex.ShutdownReason?.ReplyCode,
                                ["retryDelaySec"] = (int)RetryDelay.TotalSeconds,
                            });
                        _logger.LogWarning(ex, "RabbitMQ PRECONDITION_FAILED (406). Retrying in {RetryDelay}.", RetryDelay);
                    }
                    catch (Exception ex)
                    {
                        SetState(WorkerStates.Degraded, "Broker connection failed.", ex.Message);
                        EnqueueWorkerEvent(
                            "WARN",
                            "worker.broker_connection_failed",
                            "Broker connection failed.",
                            new Dictionary<string, object?>
                            {
                                ["error"] = ex.Message,
                                ["exceptionType"] = ex.GetType().Name,
                                ["retryDelaySec"] = (int)RetryDelay.TotalSeconds,
                            });
                        _logger.LogWarning(ex, "RabbitMQ connection attempt failed.");
                    }
                    finally
                    {
                        if (stoppingToken.IsCancellationRequested)
                        {
                            CancelConsumers();
                        }
                        else
                        {
                            DisposeMessaging();
                        }
                    }

                    if (intakeToken.IsCancellationRequested || _sessionInvalid)
                        break;

                    await DelayBeforeRetry(intakeToken);
                }
            }
            finally
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    SetState(WorkerStates.Draining, "Worker draining.");
                    await DrainInFlightJobsAsync(_runnerOptions.DrainGracePeriod);
                }

                sessionCts.Cancel();
                await DrainInFlightJobsAsync(TimeSpan.FromSeconds(12));
                await AwaitSilently(heartbeatTask);
                DisposeMessaging();
            }

            if (stoppingToken.IsCancellationRequested)
                break;

            if (_sessionInvalid)
            {
                _logger.LogInformation("Worker session expired. Re-bootstrapping.");
                continue;
            }

            await DelayBeforeRetry(stoppingToken);
        }

        using var shutdownCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await TrySendShutdownAsync(shutdownCts.Token);
        SetState(WorkerStates.Stopped, "Worker stopped.");
        DisposeMessaging();
    }

    private async Task BootstrapWorkerAsync(IReadOnlyCollection<string> supportedHandlers, CancellationToken stoppingToken)
    {
        SetState(WorkerStates.Starting, "Bootstrapping worker.");

        var bootstrapRequest = BuildBootstrapRequest(supportedHandlers);
        var bootstrapResponse = await _apiClient.PostWorkerBootstrapAsync(bootstrapRequest, stoppingToken);
        ValidateBootstrapResponse(bootstrapResponse);
        ApplyLocalBrokerOverride(bootstrapResponse);

        _bootstrap = bootstrapResponse;
        _workerId = bootstrapResponse.WorkerId!;
        _workerSessionToken = bootstrapResponse.WorkerSessionToken!;
        _stageResultQueue = string.IsNullOrWhiteSpace(bootstrapResponse.Queues.StageResult)
            ? PipelineChannels.StageResult
            : bootstrapResponse.Queues.StageResult;
        _stageSetStatusQueue = string.IsNullOrWhiteSpace(bootstrapResponse.Queues.StageSetStatus)
            ? PipelineChannels.StageSetStatus
            : bootstrapResponse.Queues.StageSetStatus;
        _stageNextQueues = BuildStageNextQueueNames(supportedHandlers, bootstrapResponse);
        ResetStageNextQueueCoverage();

        SetState(WorkerStates.Starting, "Worker bootstrap completed.");
        await FlushPendingWorkerEventsAsync(stoppingToken);
    }

    private WorkerBootstrapRequest BuildBootstrapRequest(IReadOnlyCollection<string> supportedHandlers)
        => WorkerRuntime.Bootstrap(_runnerOptions, supportedHandlers);

    private static void ValidateBootstrapResponse(WorkerBootstrapResponse bootstrapResponse)
    {
        if (string.IsNullOrWhiteSpace(bootstrapResponse.WorkerId))
            throw new InvalidOperationException("Bootstrap response is missing workerId.");

        if (string.IsNullOrWhiteSpace(bootstrapResponse.WorkerSessionToken))
            throw new InvalidOperationException("Bootstrap response is missing workerSessionToken.");

        if (!string.Equals(bootstrapResponse.MessageBroker.Type, "rabbitmq", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unsupported message broker type: '{bootstrapResponse.MessageBroker.Type}'.");

        if (string.IsNullOrWhiteSpace(bootstrapResponse.MessageBroker.ConnectionString))
            throw new InvalidOperationException("Bootstrap response is missing messageBroker.connectionString.");

        if (string.IsNullOrWhiteSpace(bootstrapResponse.Application.AppId))
            throw new InvalidOperationException("Bootstrap response is missing application.appId.");
    }

    private static void ApplyLocalBrokerOverride(WorkerBootstrapResponse bootstrapResponse)
    {
        var overrideConnectionString = Environment.GetEnvironmentVariable("PIPELOGIQ_RABBITMQ_URL");
        if (string.IsNullOrWhiteSpace(overrideConnectionString))
            return;

        bootstrapResponse.MessageBroker.ConnectionString = overrideConnectionString.Trim();
    }

    private static IReadOnlyList<string> BuildStageNextQueueNames(
        IReadOnlyCollection<string> supportedHandlers,
        WorkerBootstrapResponse bootstrapResponse)
    {
        var appId = bootstrapResponse.Application.AppId!;
        var pattern = string.IsNullOrWhiteSpace(bootstrapResponse.Queues.StageNextPattern)
            ? "{appId}_{handler}_StageNext"
            : bootstrapResponse.Queues.StageNextPattern;

        return supportedHandlers
            .Select(handler =>
                pattern
                    .Replace("{appId}", appId, StringComparison.OrdinalIgnoreCase)
                    .Replace("{handler}", handler, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private async Task RunHeartbeatLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (string.IsNullOrWhiteSpace(_workerId) || string.IsNullOrWhiteSpace(_workerSessionToken))
                return;

            try
            {
                await _apiClient.PostWorkerHeartbeatAsync(_workerSessionToken, BuildHeartbeatRequest(), stoppingToken);
                await FlushPendingWorkerEventsAsync(stoppingToken);

                if (_connection?.IsOpen == true)
                    SetReadyStateForCurrentConnection();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (HttpRequestException ex) when (IsSessionAuthFailure(ex))
            {
                _sessionInvalid = true;
                SetState(WorkerStates.Degraded, "Worker session rejected by server.", ex.Message);
                EnqueueWorkerEvent(
                    "ERROR",
                    "worker.session_rejected",
                    "Worker session rejected by server.",
                    new Dictionary<string, object?>
                    {
                        ["statusCode"] = ex.StatusCode?.ToString(),
                        ["error"] = ex.Message,
                    });
                _logger.LogWarning(
                    "Worker heartbeat rejected with {StatusCode}. Re-bootstrap is required.",
                    ex.StatusCode);
                return;
            }
            catch (Exception ex)
            {
                SetState(WorkerStates.Degraded, "Failed to send heartbeat.", ex.Message);
                EnqueueWorkerEvent(
                    "WARN",
                    "worker.heartbeat_failed",
                    "Failed to send heartbeat.",
                    new Dictionary<string, object?>
                    {
                        ["error"] = ex.Message,
                        ["exceptionType"] = ex.GetType().Name,
                    });
                _logger.LogWarning(ex, "Failed to send worker heartbeat.");
            }

            try
            {
                await Task.Delay(GetHeartbeatInterval(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private WorkerHeartbeatRequest BuildHeartbeatRequest()
    {
        var (state, message, lastError) = SnapshotState();

        return new WorkerHeartbeatRequest
        {
            WorkerId = _workerId!,
            State = state,
            UptimeSec = Math.Max(0, (long)(DateTimeOffset.UtcNow - _startedAt).TotalSeconds),
            BrokerConnected = _connection?.IsOpen == true,
            InFlightJobs = Interlocked.Read(ref _inFlightJobs),
            JobsProcessed = Interlocked.Read(ref _jobsProcessed),
            JobsFailed = Interlocked.Read(ref _jobsFailed),
            QueueLag = GetQueueLag(),
            CpuPercent = GetCpuPercent(),
            MemoryMb = Math.Round(GC.GetTotalMemory(false) / (1024d * 1024d), 2),
            LastError = lastError,
            Message = message,
            Metadata = BuildHeartbeatMetadata(),
        };
    }

    private Dictionary<string, object?> BuildHeartbeatMetadata()
    {
        var metadata = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["workerName"] = ResolveWorkerName(),
        };

        if (!string.IsNullOrWhiteSpace(_bootstrap?.ConfigVersion))
            metadata["configVersion"] = _bootstrap.ConfigVersion;

        if (!string.IsNullOrWhiteSpace(_bootstrap?.Application.AppId))
            metadata["appId"] = _bootstrap.Application.AppId;

        if (!string.IsNullOrWhiteSpace(_bootstrap?.MessageBroker.Type))
            metadata["brokerType"] = _bootstrap.MessageBroker.Type;

        var (activeStageNext, totalStageNext, missingStageNextNames) = SnapshotStageNextQueueCoverage();
        metadata["stageNextQueuesActive"] = activeStageNext;
        metadata["stageNextQueuesTotal"] = totalStageNext;
        metadata["stageNextQueuesMissing"] = Math.Max(0, totalStageNext - activeStageNext);
        if (missingStageNextNames.Length > 0)
            metadata["stageNextQueuesMissingNames"] = missingStageNextNames;

        return metadata;
    }

    private bool ConnectAndSubscribe(CancellationToken stoppingToken)
    {
        if (_bootstrap is null)
            throw new InvalidOperationException("Worker is not bootstrapped.");

        var factory = new ConnectionFactory
        {
            Uri = new Uri(_bootstrap.MessageBroker.ConnectionString!),
            DispatchConsumersAsync = true,
            ConsumerDispatchConcurrency = _runnerOptions.MaxConcurrency,
            AutomaticRecoveryEnabled = true,
            TopologyRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
            RequestedHeartbeat = TimeSpan.FromSeconds(30),
            ClientProvidedName = $"PipelogiqSDK.Runner/{ResolveWorkerName()}",
        };

        _connection = factory.CreateConnection();
        _publishChannel = _connection.CreateModel();
        _publishChannel.ConfirmSelect();
        if (!EnsureQueueExists(_stageResultQueue))
            return false;

        if (!EnsureQueueExists(_stageSetStatusQueue))
            return false;

        ResetStageNextQueueCoverage();

        var prefetch = ResolvePrefetch();

        foreach (var queue in _stageNextQueues)
        {
            if (!EnsureQueueExists(queue, markWorkerDegradedOnMissing: false))
            {
                MarkStageNextQueueMissing(queue);
                continue;
            }

            SubscribeToStageNextQueue(queue, prefetch, stoppingToken);
        }

        return true;
    }

    private async Task WaitForReconnectSignalAsync(CancellationToken stoppingToken, CancellationToken executionToken)
    {
        var consecutiveClosedChecks = 0;
        const int maxClosedChecksBeforeReconnect = 4;

        while (!stoppingToken.IsCancellationRequested)
        {
            if (_sessionInvalid)
                return;

            if (_connection is null || !_connection.IsOpen)
            {
                consecutiveClosedChecks++;
                if (consecutiveClosedChecks >= maxClosedChecksBeforeReconnect)
                {
                    SetState(WorkerStates.Degraded, "Broker connection is closed.");
                    return;
                }

                _logger.LogWarning(
                    "Broker connection not open (check {Check}/{Max}). Waiting for auto-recovery…",
                    consecutiveClosedChecks, maxClosedChecksBeforeReconnect);
            }
            else
            {
                consecutiveClosedChecks = 0;
                TrySubscribeMissingStageNextQueues(executionToken);
            }

            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task HandleMessageAsync(IModel channel, BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        if (_shutdownToken.IsCancellationRequested || stoppingToken.IsCancellationRequested || _sessionInvalid)
        {
            SafeNack(channel, delivery.DeliveryTag, requeue: true);
            return;
        }

        var rawMessage = string.Empty;
        StageNextDto? parsedMessage;
        try
        {
            rawMessage = Encoding.UTF8.GetString(delivery.Body.ToArray());
            parsedMessage = PipelineMessageSerializer.Deserialize<StageNextDto>(rawMessage);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _jobsFailed);
            SetState(WorkerStates.Degraded, "Received malformed stage payload.", ex.Message);
            EnqueueWorkerEvent(
                "WARN",
                "worker.stage_payload_invalid",
                "Received malformed stage payload.",
                new Dictionary<string, object?>
                {
                    ["error"] = ex.Message,
                });
            _logger.LogWarning(ex, "Received malformed StageNext payload.");
            SafeAck(channel, delivery.DeliveryTag);
            return;
        }

        if (parsedMessage is null || parsedMessage.StageId <= 0 || string.IsNullOrWhiteSpace(parsedMessage.StageHandlerName))
        {
            Interlocked.Increment(ref _jobsFailed);
            _logger.LogWarning("Dropping invalid StageNext payload.");
            SafeAck(channel, delivery.DeliveryTag);
            return;
        }

        Interlocked.Increment(ref _inFlightJobs);
        try
        {
            _logger.LogInformation(
                "Received StageNext for pipeline {PipelineId}, stage {StageId}, attempt {Attempt}, handler {Handler}.",
                parsedMessage.PipelineId,
                parsedMessage.StageId,
                parsedMessage.Attempt,
                parsedMessage.StageHandlerName);

            StageLeaseResponse? lease = null;
            if (!string.IsNullOrWhiteSpace(parsedMessage.ExecutionId))
            {
                lease = await AcquireStageLeaseAsync(parsedMessage, stoppingToken);
                if (!lease.Acquired)
                {
                    _logger.LogInformation(
                        "Skipping stage {StageId} execution {ExecutionId}: lease denied ({Reason}).",
                        parsedMessage.StageId,
                        parsedMessage.ExecutionId,
                        lease.Reason ?? "unspecified");
                    Interlocked.Increment(ref _jobsProcessed);
                    SafeAck(channel, delivery.DeliveryTag);
                    return;
                }
            }
            else if (await IsStageAlreadyTerminalAsync(parsedMessage))
            {
                _logger.LogWarning(
                    "Skipping legacy message for stage {StageId} — stage is already in a terminal state.",
                    parsedMessage.StageId);
                Interlocked.Increment(ref _jobsProcessed);
                SafeAck(channel, delivery.DeliveryTag);
                return;
            }

            var isSuccess = await ExecuteAndPublishResult(parsedMessage, lease, stoppingToken);

            if (isSuccess)
            {
                Interlocked.Increment(ref _jobsProcessed);
            }
            else
            {
                Interlocked.Increment(ref _jobsFailed);
            }

            SafeAck(channel, delivery.DeliveryTag);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _jobsFailed);
            SetState(WorkerStates.Degraded, "Stage processing failed.", ex.Message);
            EnqueueWorkerEvent(
                "ERROR",
                "worker.stage_processing_failed",
                $"Stage processing failed for stage {parsedMessage.StageId}.",
                new Dictionary<string, object?>
                {
                    ["stageId"] = parsedMessage.StageId,
                    ["pipelineId"] = parsedMessage.PipelineId,
                    ["handler"] = parsedMessage.StageHandlerName,
                    ["error"] = ex.Message,
                });
            _logger.LogError(
                ex,
                "Processing failed for stage {StageId}. Message disposition follows DLQ settings.",
                parsedMessage.StageId);
            await RetryOrRequeueAsync(channel, delivery, rawMessage, stoppingToken);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlightJobs);
        }
    }

    private async Task<bool> ExecuteAndPublishResult(
        StageNextDto stage,
        StageLeaseResponse? lease,
        CancellationToken stoppingToken)
    {
        var resultDto = new WorkerStageResultMessage
        {
            PipelineId = stage.PipelineId,
            StageId = stage.StageId,
            ExecutionId = stage.ExecutionId,
            Attempt = stage.Attempt,
        };

        var logger = new PipelineLogger();
        using var executionCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        if (stage.TimeoutSeconds is > 0)
            executionCts.CancelAfter(TimeSpan.FromSeconds(stage.TimeoutSeconds.Value));

        var leaseState = new LeaseMonitorState();
        using var leaseMonitorCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var leaseMonitorTask = lease is not null
            ? RunLeaseRenewalAsync(stage, lease, executionCts, leaseState, leaseMonitorCts.Token)
            : Task.CompletedTask;

        try
        {
            try
            {
                var executionData = BuildExecutionData(stage);
                executionData.Logger = logger;
                executionData.CancellationToken = executionCts.Token;
                logger.Info(
                    $"Stage execution starting [stageId={stage.StageId}, handler={stage.StageHandlerName}, pipelineId={stage.PipelineId}, attempt={stage.Attempt}]");

                if (string.IsNullOrWhiteSpace(stage.ExecutionId))
                {
                    using var publishCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await SetStatusToRunning(stage.StageId, publishCts.Token);
                }

                var stageResult = await WorkerRuntime.ExecuteAsync(_stageExecutor, executionData);

                resultDto.Result = stageResult.Result;
                resultDto.IsSuccess = stageResult.IsSuccess;
                resultDto.ErrorCode = stageResult.ErrorCode;
                resultDto.Retryable = (stageResult as IClassifiedStageResult)?.Retryable;
                resultDto.ContextItems = stageResult.ContextItems;
                resultDto.NextStageId = stageResult.NextStageId;
                resultDto.RunNextIfCurrentFailed = stageResult.RunNextIfCurrentFailed;
                resultDto.IsWaitingForApproval = stageResult.IsWaitingForApproval;
                resultDto.AppendedStages = stageResult.AppendedStages?
                    .Select(MapAppendedStage)
                    .ToList();
                logger.Info(
                    $"Stage execution finished [stageId={stage.StageId}, success={stageResult.IsSuccess}, waitingForApproval={stageResult.IsWaitingForApproval}, errorCode={stageResult.ErrorCode ?? "-"}, nextStageId={(stageResult.NextStageId?.ToString() ?? "-")}, contextItems={stageResult.ContextItems?.Count ?? 0}, appendedStages={stageResult.AppendedStages?.Count ?? 0}]");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (leaseState.Lost)
            {
                logger.Warning(
                    $"Stage execution cancelled after lease loss [stageId={stage.StageId}, attempt={stage.Attempt}]");
            }
            catch (OperationCanceledException)
            {
                resultDto.Result = "Stage handler exceeded its execution timeout.";
                resultDto.IsSuccess = false;
                resultDto.ErrorCode = StageErrorCodes.Timeout;
                resultDto.Retryable = true;
                logger.Error(
                    $"Stage execution timed out [stageId={stage.StageId}, attempt={stage.Attempt}]");
            }
            catch (TimeoutException)
            {
                resultDto.Result = "Upstream operation timed out.";
                resultDto.IsSuccess = false;
                resultDto.ErrorCode = StageErrorCodes.Timeout;
                resultDto.Retryable = true;
                logger.Error($"Stage execution reported a timeout [stageId={stage.StageId}]");
            }
            catch (HttpRequestException)
            {
                resultDto.Result = "Upstream transport request failed.";
                resultDto.IsSuccess = false;
                resultDto.ErrorCode = StageErrorCodes.TransportUnavailable;
                resultDto.Retryable = true;
                logger.Error($"Stage execution reported a transport failure [stageId={stage.StageId}]");
            }
            catch (IOException)
            {
                resultDto.Result = "Upstream transport became unavailable.";
                resultDto.IsSuccess = false;
                resultDto.ErrorCode = StageErrorCodes.TransportUnavailable;
                resultDto.Retryable = true;
                logger.Error($"Stage execution reported a transport failure [stageId={stage.StageId}]");
            }
            catch (Exception ex)
            {
                resultDto.Result = "Stage handler failed with an unclassified exception.";
                resultDto.IsSuccess = false;
                resultDto.ErrorCode = "UNHANDLED_EXCEPTION";
                resultDto.Retryable = false;
                logger.Error(
                    $"Stage execution crashed [stageId={stage.StageId}, handler={stage.StageHandlerName}, exceptionType={ex.GetType().Name}]");
            }
            finally
            {
                resultDto.Logs = logger.Logs;
            }

            if (leaseState.Lost)
            {
                _logger.LogWarning(
                    "Not publishing result for stage {StageId}, execution {ExecutionId}: execution lease was lost.",
                    stage.StageId,
                    stage.ExecutionId);
                return false;
            }

            using var resultPublishCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            resultPublishCts.CancelAfter(TimeSpan.FromSeconds(10));
            var serializedResult = PipelineMessageSerializer.Serialize(resultDto);
            _logger.LogInformation(
                "Publishing result for stage {StageId}, execution {ExecutionId}, success={IsSuccess}, errorCode={ErrorCode}.",
                stage.StageId,
                stage.ExecutionId,
                resultDto.IsSuccess,
                resultDto.ErrorCode);
            await PublishToQueueAsync(_stageResultQueue, serializedResult, resultPublishCts.Token);

            return resultDto.IsSuccess;
        }
        finally
        {
            leaseMonitorCts.Cancel();
            await AwaitSilently(leaseMonitorTask);
        }
    }

    private static WorkerAppendedStageMessage MapAppendedStage(StageInfo stage)
    {
        return new WorkerAppendedStageMessage
        {
            StageId = stage.StageId,
            PipelineId = stage.PipelineId,
            StageName = stage.StageName,
            StageHandlerName = stage.StageHandlerName,
            Description = null,
            Input = NormalizeStageInput(stage.Input),
            Options = stage.Options,
            IsEvent = stage.IsEvent,
        };
    }

    private static string? NormalizeStageInput(object? input)
    {
        return input switch
        {
            null => null,
            string text when string.IsNullOrWhiteSpace(text) => null,
            string text => text,
            _ => PipelineMessageSerializer.Serialize(input)
        };
    }

    private async Task<StageLeaseResponse> AcquireStageLeaseAsync(
        StageNextDto stage,
        CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(stage.ExecutionId))
            throw new InvalidOperationException("ExecutionId is required to acquire a stage lease.");
        if (string.IsNullOrWhiteSpace(_workerId) || string.IsNullOrWhiteSpace(_workerSessionToken))
            throw new InvalidOperationException("Worker session is required to acquire a stage lease.");

        return await _apiClient.AcquireStageLeaseAsync(
            stage.StageId,
            stage.ExecutionId,
            _workerId,
            _workerSessionToken,
            stoppingToken);
    }

    private async Task RunLeaseRenewalAsync(
        StageNextDto stage,
        StageLeaseResponse initialLease,
        CancellationTokenSource executionCts,
        LeaseMonitorState state,
        CancellationToken stoppingToken)
    {
        var leaseWorkerId = _workerId;
        var leaseSessionToken = _workerSessionToken;
        if (string.IsNullOrWhiteSpace(stage.ExecutionId) ||
            string.IsNullOrWhiteSpace(leaseWorkerId) ||
            string.IsNullOrWhiteSpace(leaseSessionToken))
        {
            state.MarkLost();
            executionCts.Cancel();
            return;
        }

        var expiresAt = initialLease.LeaseExpiresAt ?? DateTimeOffset.UtcNow.AddMinutes(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            var remaining = expiresAt - DateTimeOffset.UtcNow;
            var delay = remaining / 2;
            if (delay > TimeSpan.FromSeconds(20))
                delay = TimeSpan.FromSeconds(20);
            if (delay < TimeSpan.FromSeconds(1))
                delay = TimeSpan.FromSeconds(1);

            try
            {
                await Task.Delay(delay, stoppingToken);
                var renewed = await _apiClient.RenewStageLeaseAsync(
                    stage.StageId,
                    stage.ExecutionId,
                    leaseWorkerId,
                    leaseSessionToken,
                    stoppingToken);
                if (!renewed.Acquired)
                {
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
                    _logger.LogWarning(
                        ex,
                        "Stage {StageId} lease could not be renewed before expiry.",
                        stage.StageId);
                    state.MarkLost();
                    executionCts.Cancel();
                    return;
                }

                _logger.LogWarning(
                    ex,
                    "Transient failure renewing stage {StageId} lease; retrying.",
                    stage.StageId);
                await Task.Delay(LeaseRenewRetryDelay, stoppingToken);
            }
        }
    }

    private StageExecutionData BuildExecutionData(StageNextDto stage)
    {
        var handlerName = stage.StageHandlerName ?? throw new InvalidOperationException("StageHandlerName is required.");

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
        var handlerNames = _handlerInstances.Keys.Union(_handlerTypes.Keys).ToList();

        if (handlerNames.Count == 0)
            throw new InvalidOperationException("No handlers registered for PipelineRunner.");

        return handlerNames;
    }

    private async Task SetStatusToRunning(int stageId, CancellationToken stoppingToken)
    {
        var data = new
        {
            StageId = stageId,
            Status = "Running",
        };

        await PublishToQueueAsync(_stageSetStatusQueue, PipelineMessageSerializer.Serialize(data), stoppingToken);
    }

    private bool EnsureQueueExists(string queueName, bool markWorkerDegradedOnMissing = true)
    {
        if (!EnsureSingleQueue(queueName, null, markWorkerDegradedOnMissing)) return false;
        if (!(_bootstrap?.MessageBroker.DlqEnabled ?? false)) return true;
        var ttl = _bootstrap?.MessageBroker.DlqTtlSec ?? 0;
        IDictionary<string, object>? args = ttl > 0 ? new Dictionary<string, object>
        {
            ["x-message-ttl"] = (long)ttl * 1000,
            ["x-dead-letter-exchange"] = "",
            ["x-dead-letter-routing-key"] = queueName
        } : null;
        return EnsureSingleQueue(queueName + ".dlq", args, markWorkerDegradedOnMissing);
    }

    private bool EnsureSingleQueue(string queueName, IDictionary<string, object>? arguments, bool markDegraded)
    {
        if (_connection is null) throw new InvalidOperationException("RabbitMQ connection is not available.");
        using var probe = _connection.CreateModel();
        try { probe.QueueDeclarePassive(queueName); return true; }
        catch (OperationInterruptedException ex) when (IsQueueNotFound(ex))
        {
            if (_runnerOptions.QueueProvisioningMode != QueueProvisioningMode.Ensure)
            {
                if (markDegraded) SetState(WorkerStates.Degraded, "Waiting for RabbitMQ queues.", $"Queue '{queueName}' is missing.");
                return false;
            }
        }
        using var create = _connection.CreateModel();
        try { create.QueueDeclare(queueName, durable: true, exclusive: false, autoDelete: false, arguments: arguments); }
        catch (OperationInterruptedException ex) when (IsPreconditionFailed(ex))
        { throw BuildQueueConfigurationException(queueName, "ensure declare", ex); }
        return true;
    }

    private void SubscribeToStageNextQueue(string queueName, ushort prefetch, CancellationToken stoppingToken)
    {
        if (_connection is null || !_connection.IsOpen)
            throw new InvalidOperationException("RabbitMQ connection is not available.");

        var consumerChannel = _connection.CreateModel();
        consumerChannel.BasicQos(0, prefetch, false);

        var consumer = new AsyncEventingBasicConsumer(consumerChannel);
        var capacity = _executionSlots;
        consumer.Received += async (_, ea) =>
        {
            using var intake = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _shutdownToken);
            try { await capacity.WaitAsync(intake.Token); }
            catch (OperationCanceledException)
            {
                SafeNack(consumerChannel, ea.DeliveryTag, requeue: true);
                return;
            }
            try { await HandleMessageAsync(consumerChannel, ea, stoppingToken); }
            finally { capacity.Release(); }
        };
        consumer.ConsumerCancelled += (_, _) =>
        {
            _cancelledConsumers.Enqueue((consumerChannel, queueName));
            return Task.CompletedTask;
        };

        var consumerTag = consumerChannel.BasicConsume(queue: queueName, autoAck: false, consumer: consumer);
        _consumerChannels.Add(consumerChannel);
        _activeConsumers.Add((consumerChannel, consumerTag));
        MarkStageNextQueueSubscribed(queueName);
    }

    private void TrySubscribeMissingStageNextQueues(CancellationToken stoppingToken)
    {
        if (_connection is null || !_connection.IsOpen)
            return;

        while (_cancelledConsumers.TryDequeue(out var cancelled))
        {
            if (_activeConsumers.RemoveAll(item => ReferenceEquals(item.Channel, cancelled.Channel)) == 0) continue;
            _consumerChannels.Remove(cancelled.Channel);
            SafeDispose(cancelled.Channel);
            lock (_queueStatusSync)
            {
                _activeStageNextQueues.Remove(cancelled.Queue);
                _missingStageNextQueues.Add(cancelled.Queue);
            }
        }
        var missingQueues = SnapshotMissingStageNextQueueNames();
        if (missingQueues.Length == 0)
            return;

        var prefetch = ResolvePrefetch();
        foreach (var queue in missingQueues)
        {
            if (stoppingToken.IsCancellationRequested || _connection is null || !_connection.IsOpen)
                return;

            if (!EnsureQueueExists(queue, markWorkerDegradedOnMissing: false))
                continue;

            SubscribeToStageNextQueue(queue, prefetch, stoppingToken);
            _logger.LogInformation("Subscribed to newly available StageNext queue {QueueName}.", queue);
            SetReadyStateForCurrentConnection();
        }
    }

    private void ResetStageNextQueueCoverage()
    {
        lock (_queueStatusSync)
        {
            _activeStageNextQueues.Clear();
            _missingStageNextQueues.Clear();
            foreach (var queue in _stageNextQueues)
                _missingStageNextQueues.Add(queue);
        }
    }

    private ushort ResolvePrefetch()
    {
        var serverPrefetch = _bootstrap?.MessageBroker.Prefetch ?? 0;
        return (ushort)(serverPrefetch > 0
            ? Math.Min(serverPrefetch, _runnerOptions.MaxConcurrency)
            : _runnerOptions.MaxConcurrency);
    }

    private void MarkStageNextQueueSubscribed(string queueName)
    {
        lock (_queueStatusSync)
        {
            _missingStageNextQueues.Remove(queueName);
            _activeStageNextQueues.Add(queueName);
        }
    }

    private void MarkStageNextQueueMissing(string queueName)
    {
        lock (_queueStatusSync)
        {
            if (_activeStageNextQueues.Contains(queueName))
                return;

            _missingStageNextQueues.Add(queueName);
        }
    }

    private (int Active, int Total, string[] MissingNames) SnapshotStageNextQueueCoverage()
    {
        lock (_queueStatusSync)
        {
            return (
                _activeStageNextQueues.Count,
                _stageNextQueues.Count,
                _missingStageNextQueues.OrderBy(queue => queue, StringComparer.Ordinal).ToArray());
        }
    }

    private string[] SnapshotMissingStageNextQueueNames()
    {
        lock (_queueStatusSync)
        {
            return _missingStageNextQueues.OrderBy(queue => queue, StringComparer.Ordinal).ToArray();
        }
    }

    private void SetReadyStateForCurrentConnection()
    {
        if (_connection is null || !_connection.IsOpen)
            return;

        var (activeStageNext, totalStageNext, missingStageNextNames) = SnapshotStageNextQueueCoverage();
        if (totalStageNext == 0)
        {
            SetState(WorkerStates.Ready, "Worker connected and listening.");
            return;
        }

        if (missingStageNextNames.Length == 0)
        {
            SetState(
                WorkerStates.Ready,
                $"Worker connected. StageNext subscriptions active: {activeStageNext}/{totalStageNext}.");
            return;
        }

        SetState(
            WorkerStates.Degraded,
            $"Worker connected. StageNext subscriptions active: {activeStageNext}/{totalStageNext}. Waiting for {missingStageNextNames.Length} queue(s).");
    }

    private WorkerConfigurationException BuildQueueConfigurationException(
        string queueName,
        string operation,
        OperationInterruptedException ex)
    {
        var dlqEnabled = _bootstrap?.MessageBroker.DlqEnabled ?? false;
        var dlqTtlSec = _bootstrap?.MessageBroker.DlqTtlSec ?? 0;
        var brokerReason = ex.ShutdownReason?.ReplyText ?? ex.Message;

        return new WorkerConfigurationException(
            $"Queue '{queueName}' failed {operation} with PRECONDITION_FAILED (406). " +
            $"Expected server-compatible main/retry topology (retry enabled={dlqEnabled}, retry TTL seconds={dlqTtlSec}). " +
            $"Broker reason: {brokerReason}",
            ex);
    }

    private static bool IsQueueNotFound(OperationInterruptedException ex)
    {
        return ex.ShutdownReason?.ReplyCode == 404;
    }

    private static bool IsPreconditionFailed(OperationInterruptedException ex)
    {
        return ex.ShutdownReason?.ReplyCode == 406;
    }

    private async Task PublishToQueueAsync(string queueName, string payload, CancellationToken stoppingToken,
        IBasicProperties? originalProperties = null)
    {
        await _publishLock.WaitAsync(stoppingToken);
        try
        {
            var channel = _publishChannel;
            if (channel is null || !channel.IsOpen)
                throw new InvalidOperationException("RabbitMQ publish channel is not available.");
            var properties = channel.CreateBasicProperties();
            properties.Persistent = true;
            properties.ContentType = originalProperties?.ContentType ?? "application/json";
            properties.MessageId = originalProperties?.MessageId ?? Guid.NewGuid().ToString("D");
            properties.Headers = originalProperties?.Headers;
            BasicReturnEventArgs? returned = null;
            EventHandler<BasicReturnEventArgs> onReturn = (_, args) =>
            {
                if (args.BasicProperties?.MessageId == properties.MessageId) Volatile.Write(ref returned, args);
            };
            channel.BasicReturn += onReturn;
            try
            {
                channel.BasicPublish(exchange: "", routingKey: queueName, mandatory: true,
                    basicProperties: properties, body: Encoding.UTF8.GetBytes(payload));
                stoppingToken.ThrowIfCancellationRequested();
                channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(10));
                if (Volatile.Read(ref returned) is not null)
                    throw new IOException($"RabbitMQ returned an unroutable publication to '{queueName}'.");
            }
            finally { channel.BasicReturn -= onReturn; }
        }
        finally { _publishLock.Release(); }
    }

    private long GetQueueLag()
    {
        if (_connection is null || !_connection.IsOpen || _stageNextQueues.Count == 0)
            return 0;

        try
        {
            using var channel = _connection.CreateModel();
            long lag = 0;

            foreach (var queueName in _stageNextQueues)
            {
                var queue = channel.QueueDeclarePassive(queueName);
                lag += (long)queue.MessageCount;
            }

            return lag;
        }
        catch
        {
            return 0;
        }
    }

    private double GetCpuPercent()
    {
        try
        {
            _process.Refresh();
            var now = DateTimeOffset.UtcNow;
            var elapsedMs = (now - _lastCpuSampleAt).TotalMilliseconds;
            if (elapsedMs <= 0)
                return 0;

            var currentCpu = _process.TotalProcessorTime;
            var cpuMs = (currentCpu - _lastCpuTotal).TotalMilliseconds;

            _lastCpuSampleAt = now;
            _lastCpuTotal = currentCpu;

            var cpuPercent = cpuMs / (elapsedMs * Environment.ProcessorCount) * 100d;
            if (double.IsNaN(cpuPercent) || double.IsInfinity(cpuPercent) || cpuPercent < 0)
                return 0;

            return Math.Round(cpuPercent, 2);
        }
        catch
        {
            return 0;
        }
    }

    private TimeSpan GetHeartbeatInterval()
    {
        var interval = _bootstrap?.Heartbeat.IntervalSec ?? 15;
        if (interval <= 0)
            interval = 15;

        return TimeSpan.FromSeconds(interval);
    }

    private string ResolveWorkerName()
    {
        if (!string.IsNullOrWhiteSpace(_runnerOptions.WorkerName))
            return _runnerOptions.WorkerName;

        var fromEnv = Environment.GetEnvironmentVariable("PIPELOGIQ_WORKER_NAME");
        if (!string.IsNullOrWhiteSpace(fromEnv))
            return fromEnv;

        return "pipelogiq-dotnet-worker";
    }

    private string ResolveInstanceId()
    {
        if (!string.IsNullOrWhiteSpace(_runnerOptions.InstanceId))
            return _runnerOptions.InstanceId;

        var fromEnv = Environment.GetEnvironmentVariable("PIPELOGIQ_INSTANCE_ID");
        if (!string.IsNullOrWhiteSpace(fromEnv))
            return fromEnv;

        return $"{Environment.MachineName}-{Environment.ProcessId}";
    }

    private string ResolveWorkerVersion()
    {
        if (!string.IsNullOrWhiteSpace(_runnerOptions.WorkerVersion))
            return _runnerOptions.WorkerVersion;

        return Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
               ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
               ?? "unknown";
    }

    private static string ResolveSdkVersion()
    {
        return Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown";
    }

    private string ResolveEnvironment()
    {
        if (!string.IsNullOrWhiteSpace(_runnerOptions.Environment))
            return _runnerOptions.Environment;

        return Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
               ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
               ?? "prod";
    }

    private void SetState(string state, string? message = null, string? error = null)
    {
        string previousState;
        string? previousMessage;
        string? previousError;
        string? nextMessage;
        string? nextError;

        lock (_stateSync)
        {
            previousState = _workerState;
            previousMessage = _statusMessage;
            previousError = _lastError;

            nextMessage = string.IsNullOrWhiteSpace(message) ? _statusMessage : message.Trim();
            if (string.IsNullOrWhiteSpace(error))
            {
                nextError = state is WorkerStates.Ready or WorkerStates.Starting ? null : _lastError;
            }
            else
            {
                nextError = error.Trim();
            }

            if (previousState == state &&
                string.Equals(previousMessage, nextMessage, StringComparison.Ordinal) &&
                string.Equals(previousError, nextError, StringComparison.Ordinal))
            {
                return;
            }

            _workerState = state;
            _statusMessage = nextMessage;
            _lastError = nextError;
        }

        LogStateTransition(previousState, state, nextMessage, nextError);
        EnqueueStateTransitionEvent(previousState, state, nextMessage, nextError);
    }

    private (string State, string? Message, string? LastError) SnapshotState()
    {
        lock (_stateSync)
        {
            return (_workerState, _statusMessage, _lastError);
        }
    }

    private async Task TrySendShutdownAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(_workerId) || string.IsNullOrWhiteSpace(_workerSessionToken))
            return;

        try
        {
            await FlushPendingWorkerEventsAsync(stoppingToken);

            var shutdownRequest = new WorkerShutdownRequest
            {
                WorkerId = _workerId!,
                Reason = "Worker shutdown."
            };

            await _apiClient.PostWorkerShutdownAsync(_workerSessionToken, shutdownRequest, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to post worker shutdown.");
        }
    }

    private static bool IsSessionAuthFailure(HttpRequestException ex)
    {
        return ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
    }

    private void LogStateTransition(string previousState, string nextState, string? message, string? error)
    {
        var logMessage = BuildStateLogMessage(previousState, nextState, message, error);
        switch (nextState)
        {
            case WorkerStates.Error:
                _logger.LogError("{Message}", logMessage);
                break;
            case WorkerStates.Degraded:
                _logger.LogWarning("{Message}", logMessage);
                break;
            default:
                _logger.LogInformation("{Message}", logMessage);
                break;
        }
    }

    private void EnqueueStateTransitionEvent(string previousState, string nextState, string? message, string? error)
    {
        var details = new Dictionary<string, object?>
        {
            ["from"] = previousState,
            ["to"] = nextState,
        };

        if (!string.IsNullOrWhiteSpace(message))
            details["statusReason"] = message;

        if (!string.IsNullOrWhiteSpace(error))
            details["lastError"] = error;

        var eventType = previousState == nextState ? "worker.status_updated" : "worker.state_changed";
        EnqueueWorkerEvent(
            nextState is WorkerStates.Error ? "ERROR" : nextState is WorkerStates.Degraded ? "WARN" : "INFO",
            eventType,
            BuildStateLogMessage(previousState, nextState, message, error),
            details);
    }

    private void EnqueueWorkerEvent(
        string level,
        string eventType,
        string message,
        Dictionary<string, object?>? details = null)
    {
        if (string.IsNullOrWhiteSpace(eventType) || string.IsNullOrWhiteSpace(message))
            return;

        _pendingWorkerEvents.Enqueue(new WorkerEventItem
        {
            Timestamp = DateTime.UtcNow,
            Level = string.IsNullOrWhiteSpace(level) ? "INFO" : level.Trim().ToUpperInvariant(),
            EventType = eventType.Trim(),
            Message = message.Trim(),
            Details = details is { Count: > 0 } ? details : null,
        });

        if (!string.IsNullOrWhiteSpace(_workerId) && !string.IsNullOrWhiteSpace(_workerSessionToken))
            _ = Task.Run(() => FlushPendingWorkerEventsAsync(CancellationToken.None));
    }

    private async Task FlushPendingWorkerEventsAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(_workerId) || string.IsNullOrWhiteSpace(_workerSessionToken))
            return;

        if (_pendingWorkerEvents.IsEmpty)
            return;

        if (!await _workerEventFlushLock.WaitAsync(0, stoppingToken))
            return;

        try
        {
            while (!stoppingToken.IsCancellationRequested && !_pendingWorkerEvents.IsEmpty)
            {
                var batch = new List<WorkerEventItem>();
                while (batch.Count < 50 && _pendingWorkerEvents.TryDequeue(out var item))
                    batch.Add(item);

                if (batch.Count == 0)
                    return;

                try
                {
                    await _apiClient.PostWorkerEventAsync(_workerSessionToken, new WorkerEventRequest
                    {
                        WorkerId = _workerId!,
                        Events = batch,
                    }, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    RequeueWorkerEvents(batch);
                    throw;
                }
                catch (Exception ex)
                {
                    RequeueWorkerEvents(batch);
                    _logger.LogDebug(ex, "Failed to flush worker diagnostic events.");
                    return;
                }
            }
        }
        finally
        {
            _workerEventFlushLock.Release();
        }
    }

    private void RequeueWorkerEvents(IEnumerable<WorkerEventItem> events)
    {
        foreach (var item in events)
            _pendingWorkerEvents.Enqueue(item);
    }

    private static string BuildStateLogMessage(string previousState, string nextState, string? message, string? error)
    {
        var builder = new StringBuilder();
        if (previousState == nextState)
        {
            builder.Append("Worker status updated");
        }
        else
        {
            builder.Append("Worker state changed from ")
                .Append(previousState)
                .Append(" to ")
                .Append(nextState);
        }

        if (!string.IsNullOrWhiteSpace(message))
            builder.Append(": ").Append(message.Trim());

        if (!string.IsNullOrWhiteSpace(error))
            builder.Append(" [error=").Append(error.Trim()).Append(']');

        return builder.ToString();
    }

    private async Task<bool> IsStageAlreadyTerminalAsync(StageNextDto stage)
    {
        if (!stage.PipelineId.HasValue)
            return false;

        try
        {
            var pipeline = await _apiClient.GetPipelineAsync(stage.PipelineId.Value);
            var current = pipeline?.Stages?.FirstOrDefault(s => s.Id == stage.StageId);
            if (current is null)
                return false;

            return current.Status is "Completed" or "Failed" or "Skipped" or "Cancelled";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not verify stage {StageId} status before execution — proceeding.", stage.StageId);
            return false;
        }
    }

    private async Task RetryOrRequeueAsync(IModel channel, BasicDeliverEventArgs delivery,
        string payload, CancellationToken stoppingToken)
    {
        if (stoppingToken.IsCancellationRequested || _sessionInvalid || !(_bootstrap?.MessageBroker.DlqEnabled ?? false))
        {
            SafeNack(channel, delivery.DeliveryTag, requeue: true);
            return;
        }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            // The server's main queues have no DLX. Retry is an explicit confirmed publish.
            await PublishToQueueAsync(delivery.RoutingKey + ".dlq", payload, cts.Token, delivery.BasicProperties);
            SafeAck(channel, delivery.DeliveryTag);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Retry publication failed; returning the original delivery to its queue.");
            SafeNack(channel, delivery.DeliveryTag, requeue: true);
        }
    }

    private static async Task AwaitSilently(Task task)
    {
        try
        {
            await task;
        }
        catch
        {
        }
    }

    private static async Task DelayBeforeRetry(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(RetryDelay, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void CancelConsumers()
    {
        foreach (var (channel, consumerTag) in _activeConsumers)
        {
            try
            {
                lock (channel)
                {
                    if (channel.IsOpen)
                        channel.BasicCancel(consumerTag);
                }
            }
            catch
            {
            }
        }

        _activeConsumers.Clear();
    }

    private async Task DrainInFlightJobsAsync(TimeSpan timeout)
    {
        var inFlight = Interlocked.Read(ref _inFlightJobs);
        if (inFlight == 0)
            return;

        _logger.LogInformation("Draining {InFlight} in-flight job(s), timeout {Timeout}s.", inFlight, (int)timeout.TotalSeconds);

        var deadline = DateTimeOffset.UtcNow + timeout;
        while (Interlocked.Read(ref _inFlightJobs) > 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(250);
        }

        var remaining = Interlocked.Read(ref _inFlightJobs);
        if (remaining > 0)
            _logger.LogWarning("Drain timeout reached. {Remaining} job(s) still in-flight.", remaining);
        else
            _logger.LogInformation("All in-flight jobs drained successfully.");
    }

    private void DisposeMessaging()
    {
        _activeConsumers.Clear();

        foreach (var channel in _consumerChannels)
            SafeDispose(channel);

        _consumerChannels.Clear();
        ResetStageNextQueueCoverage();

        if (_publishChannel is not null)
        {
            SafeDispose(_publishChannel);
            _publishChannel = null;
        }

        if (_connection is not null)
        {
            SafeDispose(_connection);
            _connection = null;
        }
    }

    private static void SafeAck(IModel channel, ulong deliveryTag)
    {
        try
        {
            lock (channel)
            {
                if (channel.IsOpen)
                    channel.BasicAck(deliveryTag, multiple: false);
            }
        }
        catch
        {
        }
    }

    private static void SafeNack(IModel channel, ulong deliveryTag, bool requeue)
    {
        try
        {
            lock (channel)
            {
                if (channel.IsOpen)
                    channel.BasicNack(deliveryTag, multiple: false, requeue: requeue);
            }
        }
        catch
        {
        }
    }

    private static void SafeDispose(IModel channel)
    {
        try
        {
            if (channel.IsOpen)
                channel.Close();
        }
        catch
        {
        }

        try
        {
            channel.Dispose();
        }
        catch
        {
        }
    }

    private static void SafeDispose(IConnection connection)
    {
        try
        {
            if (connection.IsOpen)
                connection.Close();
        }
        catch
        {
        }

        try
        {
            connection.Dispose();
        }
        catch
        {
        }
    }

    private sealed class WorkerStageResultMessage
    {
        public int? PipelineId { get; set; }
        public int StageId { get; set; }
        public string? ExecutionId { get; set; }
        public int? Attempt { get; set; }
        public string Result { get; set; } = string.Empty;
        public bool IsSuccess { get; set; }
        public string? ErrorCode { get; set; }
        public bool? Retryable { get; set; }
        public int? NextStageId { get; set; }
        public bool RunNextIfCurrentFailed { get; set; }
        public bool IsWaitingForApproval { get; set; }
        public List<StageLogDto>? Logs { get; set; }
        public List<ContextItem>? ContextItems { get; set; }
        public List<WorkerAppendedStageMessage>? AppendedStages { get; set; }
    }

    private sealed class LeaseMonitorState
    {
        private int _lost;

        public bool Lost => Volatile.Read(ref _lost) != 0;

        public void MarkLost() => Interlocked.Exchange(ref _lost, 1);
    }

    private sealed class WorkerAppendedStageMessage
    {
        public int? StageId { get; set; }
        public int? PipelineId { get; set; }
        public string? StageName { get; set; }
        public string? StageHandlerName { get; set; }
        public string? Description { get; set; }
        public string? Input { get; set; }
        public StageOptions? Options { get; set; }
        public bool? IsEvent { get; set; }
    }

    private sealed class WorkerConfigurationException(string message, Exception? innerException = null)
        : InvalidOperationException(message, innerException);

    private static class WorkerStates
    {
        public const string Starting = "starting";
        public const string Ready = "ready";
        public const string Degraded = "degraded";
        public const string Draining = "draining";
        public const string Stopped = "stopped";
        public const string Error = "error";
    }
}
