using System.Net;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Agent;
using PipelogiqSDK.Agent.Configuration;
using PipelogiqSDK.Agent.Handlers;
using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Agent.Services;
using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.Execution;

namespace PipelogiqSDK.Testing;

/// <summary>
/// Runs the production agent handlers and StageExecutor using an in-process sequential scheduler.
/// Stage inputs, context patches, and appended stages cross JSON boundaries. Built-in clients use fixtures; HTTP tools are disabled.
/// Confirmation pauses unless explicitly scripted with WithApprovalDecision. This is not a substitute
/// for server scheduling, transport, retry timing, concurrency, or durable-store integration tests.
/// </summary>
public sealed class AgentTestHarness
{
    private readonly AgentOptions _options;
    private readonly MockLlmPlanner _script = new();
    private readonly List<(bool Approved, string? Reason)> _approvals = [];
    private IAgentToolPolicy? _toolPolicy;
    private IAgentCritic? _critic;
    private IAgentLifecycleObserver? _observer;
    private ILlmPlanner? _planner;
    private IAgentSessionStore _sessions = new InMemoryAgentSessionStore();
    private IAgentNotificationRouter _notifications = new DeliveredNotifications();

    private AgentTestHarness(AgentOptions options) => _options = options;

    /// <summary>Creates a harness. ReAct mode is the default.</summary>
    public static AgentTestHarness Create(Action<AgentOptions>? configure = null)
    {
        var options = new AgentOptions { UseReActMode = true };
        configure?.Invoke(options);
        return new AgentTestHarness(options);
    }

    /// <summary>Registers a native tool, whose invocations are recorded after validation and policy checks.</summary>
    public AgentTestHarness WithNativeTool(AgentToolDefinition definition, IAgentToolHandler handler)
    {
        _options.Tools.Add(definition);
        _options.NativeHandlers[definition.Name] = handler;
        return this;
    }

    /// <summary>Configures a reusable script. Each run receives a fresh copy.</summary>
    public AgentTestHarness WithScenario(Action<AgentTestScenario> configure)
    {
        configure(new AgentTestScenario(_script));
        return this;
    }

    /// <summary>Supplies a custom planner, for example one simulating provider failures.</summary>
    public AgentTestHarness WithPlanner(ILlmPlanner planner) { _planner = planner; return this; }
    /// <summary>Supplies the production tool policy to test.</summary>
    public AgentTestHarness WithToolPolicy(IAgentToolPolicy policy) { _toolPolicy = policy; return this; }
    /// <summary>Supplies a scripted critic; real model clients are never created.</summary>
    public AgentTestHarness WithCritic(IAgentCritic critic) { _critic = critic; return this; }
    /// <summary>Supplies an observer for lifecycle assertions.</summary>
    public AgentTestHarness WithLifecycleObserver(IAgentLifecycleObserver observer) { _observer = observer; return this; }
    /// <summary>Supplies a store for multi-run session tests.</summary>
    public AgentTestHarness WithSessionStore(IAgentSessionStore sessions) { _sessions = sessions; return this; }
    /// <summary>Supplies notification routing for delivery failure tests. The default records successful delivery.</summary>
    public AgentTestHarness WithNotificationRouter(IAgentNotificationRouter notifications) { _notifications = notifications; return this; }
    /// <summary>Explicitly scripts one confirmation outcome, consumed in order during each run.</summary>
    public AgentTestHarness WithApprovalDecision(bool approved, string? reason = null)
    {
        _approvals.Add((approved, reason));
        return this;
    }

    /// <summary>
    /// Executes actual handlers. Unhandled errors are returned as failed results; caller cancellation is rethrown.
    /// Retries are not automatically simulated. Tool domain errors remain recoverable, as in production.
    /// </summary>
    public async Task<AgentTestResult> RunAsync(string userMessage, string? sessionId = null,
        Dictionary<string, object>? contextPayload = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var planner = _planner ?? _script.Fork();
        var calls = new List<string>();
        var stages = new List<AgentTestStageResult>();
        var registry = new AgentToolRegistry(_options);
        foreach (var (name, handler) in _options.NativeHandlers)
            registry.RegisterNativeHandler(name, new RecordingTool(name, handler, calls));
        using var http = new HttpClient(new FakeApi());
        var api = new PipelogiqApiClient(http, new PipelogiqRunnerOptions { ApiUrl = "http://harness.invalid", ApiKey = "test" });
        using var provider = new ServiceCollection().BuildServiceProvider();
        var executor = new StageExecutor(provider);
        var handlers = new Dictionary<string, (object Handler, Type? Input)>
        {
            [AgentConstants.OrchestratorHandlerName] = (new AgentOrchestratorHandler(planner, registry, _options, api, _observer), typeof(AgentOrchestratorInput)),
            [AgentConstants.ThinkHandlerName] = (new AgentThinkHandler(planner, registry, _options, api, _notifications, null, _sessions, _observer), null),
            [AgentConstants.ToolHandlerName] = (new AgentToolHandler(registry, _options, new NoNetworkFactory(), _toolPolicy, _observer), typeof(AgentToolCallInput)),
            [AgentConstants.ConfirmationHandlerName] = (new AgentConfirmationHandler(_notifications, _observer), typeof(AgentConfirmationInput)),
            [AgentConstants.CriticHandlerName] = (new AgentCriticHandler(new ScriptedCriticResolver(_critic), registry, _options, api, _observer), null),
            [AgentConstants.ResponderHandlerName] = (new AgentResponderHandler(planner, _notifications, _sessions, _observer, _options), null),
        };
        var items = (contextPayload ?? new()).ToDictionary(kv => kv.Key, kv => ToItem(kv.Key, kv.Value), StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<StageInfo>();
        queue.Enqueue(new StageInfo
        {
            StageHandlerName = AgentConstants.OrchestratorHandlerName,
            Input = new AgentOrchestratorInput { Message = userMessage, SessionId = sessionId }
        });
        var approvals = new Queue<(bool Approved, string? Reason)>(_approvals);
        var waiting = false;
        string? errorCode = null;
        string? errorMessage = null;
        var nextId = 0;
        var completed = false;
        while (queue.TryDequeue(out var stage))
        {
            ct.ThrowIfCancellationRequested();
            if (++nextId > Math.Max(100, _options.MaxThinkSteps * 10))
            {
                errorCode = "HARNESS_STAGE_LIMIT";
                errorMessage = "In-process stage limit reached.";
                break;
            }
            try
            {
                var (handler, inputType) = handlers[stage.StageHandlerName!];
                var result = await executor.ExecuteStageHandlerAsync(new StageExecutionData
                {
                    HandlerInstance = handler,
                    InputType = inputType,
                    JsonInput = inputType is null ? null : JsonSerializer.Serialize(stage.Input),
                    ContextItems = Roundtrip(items.Values.ToList()),
                    PipelineId = 1,
                    StageId = nextId,
                    ExecutionId = $"harness-{nextId}",
                    Attempt = 1,
                    CancellationToken = ct,
                });
                // Model the server's context patch merge, including explicit removals.
                foreach (var item in Roundtrip(result.ContextItems ?? []))
                    if (item.IsDeleted) items.Remove(item.Key); else items[item.Key] = item;
                stages.Add(new(stage.StageHandlerName!, result.IsSuccess, result.IsWaitingForApproval, result.ErrorCode));
                foreach (var appended in Roundtrip(result.AppendedStages ?? [])) queue.Enqueue(appended);
                if (result.IsWaitingForApproval)
                {
                    if (!approvals.TryDequeue(out var approval)) { waiting = true; break; }
                    items[AgentConstants.ApprovalDecision] = ToItem(AgentConstants.ApprovalDecision, approval.Approved);
                    if (!approval.Approved)
                    {
                        var reason = approval.Reason ?? "The action was cancelled by the user.";
                        items[AgentConstants.RejectionReason] = ToItem(AgentConstants.RejectionReason, reason);
                        items["agent:directAnswer"] = ToItem("agent:directAnswer", reason);
                        // Server rejection skips pending plan tools until the safe continuation.
                        while (queue.TryPeek(out var pending) && pending.StageHandlerName is not (AgentConstants.ThinkHandlerName or AgentConstants.ResponderHandlerName))
                            queue.Dequeue();
                    }
                }
                if (!result.IsSuccess && !result.IsWaitingForApproval)
                {
                    errorCode ??= result.ErrorCode ?? "STAGE_FAILED";
                    errorMessage ??= result.Result;
                    if (!queue.TryPeek(out var next) || next.Options?.RunNextIfFailed != true) break;
                }
                if (stage.StageHandlerName == AgentConstants.ResponderHandlerName) completed = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                errorCode = "UNHANDLED_EXCEPTION";
                errorMessage = ex.Message;
                break;
            }
        }
        var snapshot = items.Values.ToDictionary(i => i.Key, FromItem, StringComparer.OrdinalIgnoreCase);
        return new AgentTestResult
        {
            IsSuccess = completed && !waiting && errorCode is null,
            IsWaitingForApproval = waiting,
            ErrorCode = errorCode,
            ErrorMessage = errorMessage,
            FinalResponse = snapshot.GetValueOrDefault(AgentConstants.FinalResponse) as string ?? string.Empty,
            ToolCallsExecuted = calls,
            StageResults = stages,
            ContextSnapshot = snapshot,
        };
    }

    private static T Roundtrip<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    private static ContextItem ToItem(string key, object? value) => new()
    {
        Key = key,
        Value = JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object)),
        ValueType = (value?.GetType() ?? typeof(object)).AssemblyQualifiedName!
    };
    private static object FromItem(ContextItem item) => JsonSerializer.Deserialize(item.Value,
        Type.GetType(item.ValueType) ?? typeof(object), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    private sealed class RecordingTool(string name, IAgentToolHandler inner, List<string> calls) : IAgentToolHandler
    {
        public Task<AgentToolOutput> ExecuteAsync(IReadOnlyDictionary<string, object?> parameters, IStageContext? context = null, CancellationToken ct = default)
        { calls.Add(name); return inner.ExecuteAsync(parameters, context, ct); }
    }
    private sealed class ScriptedCriticResolver(IAgentCritic? critic) : IAgentCriticResolver
    {
        public IAgentCritic Resolve(AgentLlmProvider provider) => critic ?? throw new InvalidOperationException("Use WithCritic to configure the harness critic.");
    }
    private sealed class DeliveredNotifications : IAgentNotificationRouter
    {
        public Task<AgentNotificationDispatchResult> NotifyAsync(IStageContext? context, AgentNotification notification, CancellationToken ct = default)
            => Task.FromResult(new AgentNotificationDispatchResult { Delivered = true, Channel = "test" });
    }
    private sealed class FakeApi : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"id\":1,\"stages\":[]}") });
    }
    private sealed class NoNetworkFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new NoNetwork());
        private sealed class NoNetwork : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
                => throw new InvalidOperationException("HTTP tools are disabled in AgentTestHarness. Register a native fixture.");
        }
    }
}

/// <summary>Observed outcome of a production stage in the harness.</summary>
public sealed record AgentTestStageResult(string HandlerName, bool IsSuccess, bool IsWaitingForApproval, string? ErrorCode);

/// <summary>Outcome of the in-process agent run, including terminal and waiting states.</summary>
public sealed class AgentTestResult
{
    /// <summary>True only when the responder completed and no stage failed. Tool domain failures may be recovered by the planner.</summary>
    public bool IsSuccess { get; init; }
    /// <summary>True when confirmation paused without an explicitly scripted decision.</summary>
    public bool IsWaitingForApproval { get; init; }
    /// <summary>Stage failure classification, if present.</summary>
    public string? ErrorCode { get; init; }
    /// <summary>Diagnostic failure message, if present.</summary>
    public string? ErrorMessage { get; init; }
    /// <summary>Machine-readable response stored by the real responder.</summary>
    public string FinalResponse { get; init; } = string.Empty;
    /// <summary>Native tool invocations after policy and validation checks, including failed invocations.</summary>
    public IReadOnlyList<string> ToolCallsExecuted { get; init; } = [];
    /// <summary>Outcomes of each executed production handler.</summary>
    public IReadOnlyList<AgentTestStageResult> StageResults { get; init; } = [];
    /// <summary>Serialized context snapshot after applying each stage's patch.</summary>
    public IReadOnlyDictionary<string, object> ContextSnapshot { get; init; } = new Dictionary<string, object>();
    /// <summary>Reads a typed context value.</summary>
    public T? GetContextValue<T>(string key) => ContextSnapshot.TryGetValue(key, out var val) && val is T typed ? typed : default;
}