using System.Text;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Newtonsoft.Json.Linq;

using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.Execution;
using PipelogiqSDK.Runner;
using PipelogiqSDK.StageHelper;

using RabbitMQ.Client;
using RabbitMQ.Client.Events;

using Xunit;

namespace Pipelogiq.Sdk.Runtime.Tests;

public sealed class RabbitFactAttribute : FactAttribute
{
    public RabbitFactAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PIPELOGIQ_TEST_RABBITMQ_URL"))) Skip = "Set PIPELOGIQ_TEST_RABBITMQ_URL to an isolated disposable broker."; }
}

public sealed class AmqpRuntimeTests
{
    [RabbitFact]
    public Task SameHandler_ExecutesConcurrentlyWithinOneWorker() => VerifyConcurrency(3, 1, 10);

    [RabbitFact]
    public Task MultipleQueues_ShareWorkerConcurrencyLimit() => VerifyConcurrency(3, 2, 10);

    [RabbitFact]
    public Task SequentialMode_ExecutesOneDeliveryAtATime() => VerifyConcurrency(1, 1, 10);

    [RabbitFact]
    public Task ServerPrefetch_CanFurtherLimitConcurrency() => VerifyConcurrency(3, 1, 1);

    [RabbitFact]
    public Task UnspecifiedPrefetch_UsesWorkerConcurrency() => VerifyConcurrency(3, 1, 0);

    [RabbitFact]
    public async Task ConcurrentDrainDeadline_RequeuesEveryCancelledDelivery()
    {
        await using var f = new BrokerFixture(dlq: true);
        f.Options.MaxConcurrency = 3;
        var handler = new ConcurrentHandler(); f.Runner.RegisterHandler("test", handler);
        f.Start(); await f.WaitReady();
        for (var i = 1; i <= 6; i++) f.PublishStage(i);
        await WaitUntil(() => Volatile.Read(ref handler.Calls) == 3, TimeSpan.FromSeconds(4));
        f.Stop.Cancel(); await f.Running!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, handler.Calls);
        Assert.All(handler.Contexts, context => Assert.True(context.GetCancellationToken().IsCancellationRequested));
        Assert.Equal(6u, f.Control.MessageCount(f.Queue));
        Assert.Null(f.Control.BasicGet(f.Result, true));
        Assert.Null(f.Control.BasicGet(f.Queue + ".dlq", true));
    }

    private static async Task VerifyConcurrency(int limit, int queues, int prefetch)
    {
        await using var f = new BrokerFixture();
        f.Options.MaxConcurrency = limit; f.Options.DrainGracePeriod = TimeSpan.FromSeconds(3);
        f.Gateway.Bootstrap.MessageBroker.Prefetch = prefetch;
        var handler = new ConcurrentHandler(); f.Runner.RegisterHandler("test", handler);
        if (queues > 1) f.Runner.RegisterHandler("other", handler);
        f.Start(); await f.WaitReady();
        for (var i = 1; i <= 12; i++)
        {
            var stage = f.Stage(i);
            if (queues > 1 && i % 2 == 0) stage.StageHandlerName = "other";
            var queue = f.Queue.Replace("_test_", "_" + stage.StageHandlerName + "_");
            f.Publish(queue, System.Text.Json.JsonSerializer.Serialize(stage), "stage-" + i);
        }
        var expected = prefetch > 0 ? Math.Min(limit, prefetch * queues) : limit;
        try
        {
            await WaitUntil(() => Volatile.Read(ref handler.Calls) == expected, TimeSpan.FromSeconds(5));
            await Task.Delay(150);
            Assert.Equal(expected, handler.Calls); Assert.Equal(expected, f.Gateway.Acquisitions);
            handler.Completions.Release();
            await WaitUntil(() => Volatile.Read(ref handler.Calls) == expected + 1, TimeSpan.FromSeconds(5));
            f.Stop.Cancel(); handler.Completions.Release(expected);
            await f.Running!.WaitAsync(TimeSpan.FromSeconds(6));
            Assert.Equal(expected + 1, handler.Calls);
            var results = new List<int>();
            for (var i = 0; i <= expected; i++)
            {
                var result = JObject.Parse(Encoding.UTF8.GetString((await f.Get(f.Result, true))!.Body.ToArray()));
                Assert.True(result["isSuccess"]!.Value<bool>());
                results.Add(result["stageId"]!.Value<int>());
            }
            Assert.Equal(expected + 1, results.Distinct().Count());
            Assert.Null(f.Control.BasicGet(f.Result, true));
            Assert.Equal(12 - expected - 1, (int)f.Control.MessageCount(f.Queue) +
                (queues > 1 ? (int)f.Control.MessageCount(f.Queue.Replace("_test_", "_other_")) : 0));
        }
        finally { f.Stop.Cancel(); handler.Completions.Release(12); }
    }

    [RabbitFact]
    public async Task Ensure_DeclaresServerCompatibleMainAndRetryQueues()
    {
        await using var f = new BrokerFixture(dlq: true, ttl: 2); f.ConnectDirect();
        Assert.True((bool)Private.Invoke(f.Runner, "EnsureQueueExists", f.Queue, true)!);
        // Active redeclarations verify exact broker topology, not only local argument builders.
        f.Control.QueueDeclare(f.Queue, true, false, false, null);
        f.Control.QueueDeclare(f.Queue + ".dlq", true, false, false, new Dictionary<string, object>
        {
            ["x-message-ttl"] = 2000L,
            ["x-dead-letter-exchange"] = "",
            ["x-dead-letter-routing-key"] = f.Queue
        });
    }

    [RabbitFact]
    public async Task FailedDelivery_IsPublishedToRetryQueueBeforeOriginalAck()
    {
        await using var f = new BrokerFixture(dlq: true, ttl: 60); f.ConnectDirect();
        Private.Invoke(f.Runner, "EnsureQueueExists", f.Queue, true);
        f.Publish(f.Queue, "body", "stable-id"); var delivery = await f.Get(f.Queue, false);
        await Private.Call(f.Runner, "RetryOrRequeueAsync", f.Control, Event(delivery!), "body", CancellationToken.None);
        var retry = await f.Get(f.Queue + ".dlq", true);
        Assert.Equal("body", Encoding.UTF8.GetString(retry!.Body.ToArray())); Assert.Equal("stable-id", retry.BasicProperties.MessageId);
        Assert.Null(f.Control.BasicGet(f.Queue, true));
    }

    [RabbitFact]
    public async Task RetryQueueTtl_ReturnsDeliveryToMainQueue()
    {
        await using var f = new BrokerFixture(dlq: true, ttl: 1); f.ConnectDirect(); Private.Invoke(f.Runner, "EnsureQueueExists", f.Queue, true);
        f.Publish(f.Queue, "retry", "ttl-id"); var delivery = await f.Get(f.Queue, false);
        await Private.Call(f.Runner, "RetryOrRequeueAsync", f.Control, Event(delivery!), "retry", CancellationToken.None);
        var retried = await f.Get(f.Queue, true); Assert.Equal("ttl-id", retried!.BasicProperties.MessageId);
    }

    [RabbitFact]
    public async Task MissingRetryQueue_ReturnsOriginalDeliveryInsteadOfDroppingIt()
    {
        await using var f = new BrokerFixture(dlq: true); f.ConnectDirect(); f.Control.QueueDeclare(f.Queue, true, false, false, null);
        f.Publish(f.Queue, "keep", "keep-id"); var delivery = await f.Get(f.Queue, false);
        await Private.Call(f.Runner, "RetryOrRequeueAsync", f.Control, Event(delivery!), "keep", CancellationToken.None);
        var redelivered = await f.Get(f.Queue, true); Assert.True(redelivered!.Redelivered); Assert.Equal("keep-id", redelivered.BasicProperties.MessageId);
    }

    [RabbitFact]
    public async Task MandatoryUnroutableResult_IsReportedAsFailureDespiteBrokerConfirm()
    {
        await using var f = new BrokerFixture(); f.ConnectDirect();
        await Assert.ThrowsAsync<IOException>(() => Private.Call(f.Runner, "PublishToQueueAsync", f.Queue + "_absent", "result", CancellationToken.None, null));
    }

    [RabbitFact]
    public async Task BrokerConsumerCancellation_ResubscribesAfterQueueRecreation()
    {
        await using var f = new BrokerFixture(); f.Runner.RegisterHandler("test", TestHandler.Success()); f.Start();
        await f.WaitReady(); f.PublishStage(1); Assert.NotNull(await f.Get(f.Result, true));
        f.Control.QueueDelete(f.Queue, false, false); f.Control.QueueDeclare(f.Queue, true, false, false, null);
        f.PublishStage(2); Assert.NotNull(await f.Get(f.Result, true, TimeSpan.FromSeconds(12)));
        Assert.Equal(2, f.Gateway.Acquisitions);
    }

    [RabbitFact]
    public async Task GracefulStop_FinishesInFlightHandlerAndPublishesItsResult()
    {
        await using var f = new BrokerFixture(); f.Options.DrainGracePeriod = TimeSpan.FromSeconds(2);
        var handler = new GatedHandler(); f.Runner.RegisterHandler("test", handler); f.Start(); await f.WaitReady(); f.PublishStage(1);
        var context = await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(4)); f.Stop.Cancel();
        Assert.False(context!.GetCancellationToken().IsCancellationRequested);
        handler.Finish.SetResult(StageResult.Success("drained")); await f.Running!.WaitAsync(TimeSpan.FromSeconds(5));
        var result = JObject.Parse(Encoding.UTF8.GetString((await f.Get(f.Result, true))!.Body.ToArray()));
        Assert.True(result["isSuccess"]!.Value<bool>()); Assert.Equal("drained", result["result"]!.Value<string>());
    }

    [RabbitFact]
    public async Task DrainDeadline_RequeuesCancelledExecution_EvenWithDlqEnabled()
    {
        await using var f = new BrokerFixture(dlq: true); f.Options.DrainGracePeriod = TimeSpan.FromMilliseconds(150);
        var handler = new GatedHandler(); f.Runner.RegisterHandler("test", handler); f.Start(); await f.WaitReady(); f.PublishStage(1);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(4)); f.Stop.Cancel(); await f.Running!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(await f.Get(f.Queue, true)); Assert.Null(f.Control.BasicGet(f.Queue + ".dlq", true)); Assert.Null(f.Control.BasicGet(f.Result, true));
        handler.Finish.SetResult(StageResult.Success("late")); await Task.Delay(100); Assert.Null(f.Control.BasicGet(f.Result, true));
    }

    [RabbitFact]
    public async Task TimeoutOfUncooperativeHandler_PublishesRetryableTimeout()
    {
        await using var f = new BrokerFixture(); var handler = new GatedHandler(); f.Runner.RegisterHandler("test", handler); f.Start(); await f.WaitReady();
        var stage = f.Stage(1); stage.TimeoutSeconds = 1; f.PublishStage(stage);
        var result = JObject.Parse(Encoding.UTF8.GetString((await f.Get(f.Result, true))!.Body.ToArray()));
        Assert.Equal(StageErrorCodes.Timeout, result["errorCode"]!.Value<string>()); Assert.True(result["retryable"]!.Value<bool>());
        handler.Finish.SetResult(StageResult.Success("late")); await Task.Delay(100); Assert.Null(f.Control.BasicGet(f.Result, true));
    }

    [RabbitFact]
    public async Task LostLease_SuppressesResult_AndDoesNotRequeueStaleExecution()
    {
        await using var f = new BrokerFixture(); var handler = new GatedHandler(); f.Runner.RegisterHandler("test", handler);
        f.Gateway.Acquire = (_, _) => Task.FromResult(FakeGateway.Lease(2));
        f.Gateway.Renew = (_, _) => Task.FromResult(FakeGateway.Lease(acquired: false));
        f.Start(); await f.WaitReady(); f.PublishStage(1);
        var context = await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
        await WaitUntil(() => context!.GetCancellationToken().IsCancellationRequested, TimeSpan.FromSeconds(4));
        await WaitUntil(() => Private.Get<long>(f.Runner, "_inFlightJobs") == 0, TimeSpan.FromSeconds(2));
        Assert.Null(f.Control.BasicGet(f.Result, true)); Assert.Null(f.Control.BasicGet(f.Queue, true));
        handler.Finish.SetResult(StageResult.Success("late"));
    }

    [RabbitFact]
    public async Task LeaseApiFailure_UsesConfirmedRetryQueue()
    {
        await using var f = new BrokerFixture(dlq: true, ttl: 60); f.Runner.RegisterHandler("test", TestHandler.Success());
        f.Gateway.Acquire = (_, _) => Task.FromResult(FakeGateway.Json(new { }, System.Net.HttpStatusCode.ServiceUnavailable));
        f.Start(); await f.WaitReady(); f.PublishStage(1);
        var retry = await f.Get(f.Queue + ".dlq", true); Assert.NotNull(retry); Assert.Null(f.Control.BasicGet(f.Queue, true));
        Assert.Null(f.Control.BasicGet(f.Result, true));
    }

    [RabbitFact]
    public async Task MalformedStageId_IsAcknowledgedWithoutExecuting()
    {
        await using var f = new BrokerFixture(); var handler = TestHandler.Success(); f.Runner.RegisterHandler("test", handler);
        f.Start(); await f.WaitReady(); f.PublishStage(0);
        await WaitUntil(() => Private.Get<long>(f.Runner, "_jobsFailed") > 0, TimeSpan.FromSeconds(3));
        Assert.Equal(0, handler.Calls); Assert.Equal(0, f.Gateway.Acquisitions); Assert.Null(f.Control.BasicGet(f.Queue, true));
    }

    [RabbitFact]
    public async Task MissingHandlerQueues_AreDegradedNotReady()
    {
        await using var f = new BrokerFixture(); f.Options.QueueProvisioningMode = QueueProvisioningMode.AssertOnly;
        f.Control.QueueDeclare(f.Result, true, false, false, null); f.Control.QueueDeclare(f.Status, true, false, false, null);
        f.Runner.RegisterHandler("test", TestHandler.Success()); f.Start();
        await WaitUntil(() => Private.Get<string>(f.Runner, "_workerState") == "degraded", TimeSpan.FromSeconds(4));
    }

    private static BasicDeliverEventArgs Event(BasicGetResult d) => new()
    {
        DeliveryTag = d.DeliveryTag,
        RoutingKey = d.RoutingKey,
        Exchange = d.Exchange,
        Redelivered = d.Redelivered,
        BasicProperties = d.BasicProperties,
        Body = d.Body
    };
    internal static async Task WaitUntil(Func<bool> predicate, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!predicate()) await Task.Delay(30, cts.Token);
    }

    private sealed class BrokerFixture : IAsyncDisposable
    {
        internal readonly FakeGateway Gateway = new();
        internal readonly CancellationTokenSource Stop = new();
        internal readonly PipelogiqRunnerOptions Options = new() { ApiKey = "test", ApiUrl = "http://fake", QueueProvisioningMode = QueueProvisioningMode.Ensure, DrainGracePeriod = TimeSpan.FromMilliseconds(200) };
        internal readonly string Queue, Result, Status;
        internal readonly PipelineRunner Runner;
        internal readonly IModel Control;
        internal Task? Running;
        private readonly IConnection _connection;
        private readonly ServiceProvider _provider = new ServiceCollection().BuildServiceProvider();
        private readonly HttpClient _http;
        private readonly string _url = Environment.GetEnvironmentVariable("PIPELOGIQ_TEST_RABBITMQ_URL")!;
        internal BrokerFixture(bool dlq = false, int ttl = 10)
        {
            var app = "audit_" + Guid.NewGuid().ToString("N"); Queue = app + "_test_StageNext"; Result = app + "_result"; Status = app + "_status";
            Gateway.Bootstrap.Application.AppId = app;
            Gateway.Bootstrap.Queues.StageResult = Result; Gateway.Bootstrap.Queues.StageSetStatus = Status;
            Gateway.Bootstrap.MessageBroker = new() { Type = "rabbitmq", ConnectionString = _url, DlqEnabled = dlq, DlqTtlSec = ttl };
            _connection = new ConnectionFactory { Uri = new Uri(_url), AutomaticRecoveryEnabled = false }.CreateConnection(); Control = _connection.CreateModel();
            _http = new HttpClient(Gateway); Runner = new(new PipelogiqApiClient(_http, Options), Options, NullLogger<PipelineRunner>.Instance, new StageExecutor(_provider));
        }
        internal void ConnectDirect()
        {
            var conn = new ConnectionFactory { Uri = new Uri(_url), AutomaticRecoveryEnabled = false }.CreateConnection(); var publish = conn.CreateModel(); publish.ConfirmSelect();
            Private.Set(Runner, "_connection", conn); Private.Set(Runner, "_publishChannel", publish); Private.Set(Runner, "_bootstrap", Gateway.Bootstrap);
        }
        internal void Start() => Running = Runner.StartAsync(Stop.Token);
        internal Task WaitReady() => WaitUntil(() => Private.Get<string>(Runner, "_workerState") == "ready", TimeSpan.FromSeconds(5));
        internal StageNextDto Stage(int id) => new() { PipelineId = 1, StageId = id, ExecutionId = "exec-" + id, Attempt = 1, StageHandlerName = "test" };
        internal void PublishStage(int id) => PublishStage(Stage(id));
        internal void PublishStage(StageNextDto stage) => Publish(Queue, System.Text.Json.JsonSerializer.Serialize(stage), "stage-" + stage.StageId);
        internal void Publish(string queue, string body, string id)
        {
            var props = Control.CreateBasicProperties(); props.MessageId = id; props.Persistent = true; Control.BasicPublish("", queue, true, props, Encoding.UTF8.GetBytes(body));
        }
        internal async Task<BasicGetResult?> Get(string queue, bool ack, TimeSpan? timeout = null)
        {
            BasicGetResult? delivery = null;
            await WaitUntil(() => { delivery = Control.BasicGet(queue, ack); return delivery is not null; }, timeout ?? TimeSpan.FromSeconds(6)); return delivery;
        }
        public async ValueTask DisposeAsync()
        {
            Stop.Cancel();
            if (Running is not null) await Running.WaitAsync(TimeSpan.FromSeconds(15)); else Private.Invoke(Runner, "DisposeMessaging");
            foreach (var queue in new[] { Queue, Queue.Replace("_test_", "_other_"), Result, Status, Queue + ".dlq", Result + ".dlq", Status + ".dlq" })
            { using var channel = _connection.CreateModel(); try { channel.QueueDelete(queue, false, false); } catch { } }
            Control.Dispose(); _connection.Dispose(); _http.Dispose(); _provider.Dispose(); Stop.Dispose();
        }
    }
}
