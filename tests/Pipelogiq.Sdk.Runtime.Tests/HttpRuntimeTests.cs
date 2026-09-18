using System.Net;

using Newtonsoft.Json.Linq;

using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.StageHelper;

using Xunit;

namespace Pipelogiq.Sdk.Runtime.Tests;

public sealed class HttpRuntimeTests
{
    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(404)]
    public async Task PermanentResultRejection_DropsDelivery(int code)
    {
        using var f = new HttpFixture(); var handler = TestHandler.Success(); f.Runner.RegisterHandler("test", handler);
        f.Gateway.Report = (_, _) => Task.FromResult(FakeGateway.Json(new { detail = "invalid" }, (HttpStatusCode)code));
        await f.Process();
        Assert.Equal(1, handler.Calls); Assert.Equal(1, f.Gateway.ReportCount);
        Assert.False(FakeGateway.Value(Assert.Single(f.Gateway.Acks), "requeue")!.Value<bool>());
    }

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(404)]
    public async Task PermanentAcquireRejection_DropsWithoutCallingHandler(int code)
    {
        using var f = new HttpFixture(); var handler = TestHandler.Success(); f.Runner.RegisterHandler("test", handler);
        f.Gateway.Acquire = (_, _) => Task.FromResult(FakeGateway.Json(new { }, (HttpStatusCode)code));
        await f.Process(); Assert.Equal(0, handler.Calls); Assert.Empty(f.Gateway.Reports);
        Assert.False(FakeGateway.Value(Assert.Single(f.Gateway.Acks), "requeue")!.Value<bool>());
    }

    [Fact]
    public async Task DeniedLease_DoesNotExecuteOrReport()
    {
        using var f = new HttpFixture(); var handler = TestHandler.Success(); f.Runner.RegisterHandler("test", handler);
        f.Gateway.Acquire = (_, _) => Task.FromResult(FakeGateway.Lease(acquired: false));
        await f.Process(); Assert.Equal(0, handler.Calls); Assert.Empty(f.Gateway.Reports);
        Assert.False(FakeGateway.Value(Assert.Single(f.Gateway.Acks), "requeue")!.Value<bool>());
    }

    [Fact]
    public async Task RenewedLease_AllowsRetryAfterInitialExpiry_WithoutReexecutingHandler()
    {
        using var f = new HttpFixture();
        var handler = new TestHandler(async _ => { await Task.Delay(2500); return StageResult.Success("ok"); }); f.Runner.RegisterHandler("test", handler);
        f.Gateway.Acquire = (_, _) => Task.FromResult(FakeGateway.Lease(2));
        f.Gateway.Renew = (_, _) => Task.FromResult(FakeGateway.Lease(60));
        f.Gateway.Report = (n, _) => Task.FromResult(FakeGateway.Json(new { }, n == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Accepted));
        await f.Process().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(f.Gateway.Renewals >= 1); Assert.Equal(2, f.Gateway.ReportCount); Assert.Equal(1, handler.Calls);
        Assert.False(FakeGateway.Value(Assert.Single(f.Gateway.Acks), "requeue")!.Value<bool>());
    }

    [Fact]
    public async Task LostLease_CancelsUncooperativeAwait_AndSuppressesResult()
    {
        using var f = new HttpFixture(); var handler = new GatedHandler(); f.Runner.RegisterHandler("test", handler);
        f.Gateway.Acquire = (_, _) => Task.FromResult(FakeGateway.Lease(2));
        f.Gateway.Renew = (_, _) => Task.FromResult(FakeGateway.Lease(acquired: false));
        await f.Process().WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Empty(f.Gateway.Reports); Assert.True((await handler.Started.Task)!.GetCancellationToken().IsCancellationRequested);
        Assert.False(FakeGateway.Value(Assert.Single(f.Gateway.Acks), "requeue")!.Value<bool>());
        handler.Finish.SetResult(StageResult.Success("late")); await Task.Delay(50); Assert.Empty(f.Gateway.Reports);
    }

    [Fact]
    public async Task Timeout_ReportsClassifiedFailure_AndNeverLateSuccess()
    {
        using var f = new HttpFixture(); var handler = new GatedHandler(); f.Runner.RegisterHandler("test", handler);
        var stage = HttpFixture.Stage(); stage.TimeoutSeconds = 1;
        await f.Process(stage).WaitAsync(TimeSpan.FromSeconds(4));
        var result = Assert.Single(f.Gateway.Reports);
        Assert.Equal(StageErrorCodes.Timeout, FakeGateway.Value(result, "errorCode")!.Value<string>());
        Assert.True(FakeGateway.Value(result, "retryable")!.Value<bool>());
        handler.Finish.SetResult(StageResult.Success("late")); await Task.Delay(50); Assert.Single(f.Gateway.Reports);
    }

    [Fact]
    public async Task ReportRequest_CannotOutliveItsLeaseDeliveryBudget()
    {
        using var f = new HttpFixture(); f.Runner.RegisterHandler("test", TestHandler.Success());
        f.Gateway.Acquire = (_, _) => Task.FromResult(FakeGateway.Lease(.3));
        f.Gateway.Report = async (_, ct) => { await Task.Delay(Timeout.InfiniteTimeSpan, ct); return FakeGateway.Json(new { }); };
        await f.Process().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(FakeGateway.Value(Assert.Single(f.Gateway.Acks), "requeue")!.Value<bool>());
    }

    [Fact]
    public async Task UnauthorizedResult_EndsSession_AndReturnsDelivery()
    {
        using var f = new HttpFixture(); using var session = new CancellationTokenSource(); f.Runner.RegisterHandler("test", TestHandler.Success());
        f.Gateway.Report = (_, _) => Task.FromResult(FakeGateway.Json(new { }, HttpStatusCode.Unauthorized));
        await f.Process(session: session);
        Assert.True(session.IsCancellationRequested); Assert.True(FakeGateway.Value(Assert.Single(f.Gateway.Acks), "requeue")!.Value<bool>());
    }

    [Fact]
    public async Task AppendedStageInput_IsSerializedAsStringOnActualHttpRequest()
    {
        using var f = new HttpFixture(); f.Runner.RegisterHandler("test", new TestHandler(_ => Task.FromResult<IStageResult>(StageResult.Success("ok",
            [new StageInfo { StageName = "next", StageHandlerName = "next", Input = new { Amount = 42 } }]))));
        await f.Process(); var report = Assert.Single(f.Gateway.Reports);
        var input = FakeGateway.Value((JObject)FakeGateway.Value(report, "appendedStages")![0]!, "input")!;
        Assert.Equal(JTokenType.String, input.Type); Assert.Equal(42, JObject.Parse(input.Value<string>()!)["Amount"]!.Value<int>());
    }

    [Fact]
    public async Task RenewalUnauthorized_EndsSessionAndSuppressesResult()
    {
        using var f = new HttpFixture(); using var session = new CancellationTokenSource();
        var handler = new GatedHandler(); f.Runner.RegisterHandler("test", handler);
        f.Gateway.Acquire = (_, _) => Task.FromResult(FakeGateway.Lease(2));
        f.Gateway.Renew = (_, _) => Task.FromResult(FakeGateway.Json(new { }, HttpStatusCode.Unauthorized));
        await f.Process(session: session).WaitAsync(TimeSpan.FromSeconds(4));
        Assert.True(session.IsCancellationRequested); Assert.Empty(f.Gateway.Reports);
        handler.Finish.SetResult(StageResult.Success("late"));
    }

    [Theory]
    [InlineData(0, "execution")]
    [InlineData(1, "")]
    public async Task MalformedDelivery_IsDroppedBeforeAcquiringLease(int stageId, string executionId)
    {
        using var f = new HttpFixture(); var handler = TestHandler.Success(); f.Runner.RegisterHandler("test", handler);
        var stage = HttpFixture.Stage(); stage.StageId = stageId; stage.ExecutionId = executionId;
        await f.Process(stage); Assert.Equal(0, f.Gateway.Acquisitions); Assert.Equal(0, handler.Calls);
        Assert.False(FakeGateway.Value(Assert.Single(f.Gateway.Acks), "requeue")!.Value<bool>());
    }

    [Fact]
    public async Task TypedInstanceRegistration_DeserializesAndExecutes()
    {
        using var f = new HttpFixture(); var handler = new Typed(); f.Runner.RegisterHandler("test", handler);
        var stage = HttpFixture.Stage(); stage.Input = "{\"amount\":42}";
        await f.Process(stage); Assert.Equal(42, handler.Amount);
        Assert.True(FakeGateway.Value(Assert.Single(f.Gateway.Reports), "isSuccess")!.Value<bool>());
    }

    [Fact]
    public async Task MissingHandlerRegistration_FailsBeforeBootstrap()
    {
        using var f = new HttpFixture();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Runner.StartAsync(CancellationToken.None));
        Assert.DoesNotContain(f.Gateway.Requests, r => r.Path.EndsWith("workers/bootstrap"));
    }

    [Fact]
    public async Task RegistrationAndSecondStart_AreRejectedWhileRunning()
    {
        using var f = new HttpFixture(); f.Runner.RegisterHandler("test", TestHandler.Success());
        using var stop = new CancellationTokenSource(); var running = f.Runner.StartAsync(stop.Token);
        await AmqpRuntimeTests.WaitUntil(() => f.Gateway.Requests.Any(r => r.Path.EndsWith("jobs/pull")), TimeSpan.FromSeconds(2));
        Assert.Throws<InvalidOperationException>(() => f.Runner.RegisterHandler("late", TestHandler.Success()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Runner.StartAsync(stop.Token));
        stop.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(3));
    }

    private sealed class TypedInput { public int Amount { get; set; } }
    private sealed class Typed : IStageHandler<TypedInput>
    {
        internal int Amount;
        public Task<IStageResult> ExecuteAsync(TypedInput input, IStageContext? context = null)
        { Amount = input.Amount; return Task.FromResult<IStageResult>(StageResult.Success("typed")); }
    }

    [Fact]
    public async Task GracefulStop_DrainsThenSendsShutdown_AndBootstrapPreservesOptions()
    {
        using var f = new HttpFixture(); f.Options.DrainGracePeriod = TimeSpan.FromSeconds(2);
        f.Options.WorkerName = "name"; f.Options.InstanceId = "instance"; f.Options.WorkerVersion = "1.2"; f.Options.Environment = "test";
        f.Options.Metadata = new() { { "region", "eu" } }; f.Options.Capabilities = new() { { "custom", true } };
        var handler = new GatedHandler(); f.Runner.RegisterHandler("test", handler); f.PullOnce();
        using var stop = new CancellationTokenSource(); var running = f.Runner.StartAsync(stop.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(2)); stop.Cancel();
        Assert.False(running.IsCompleted); handler.Finish.SetResult(StageResult.Success("drained"));
        await running.WaitAsync(TimeSpan.FromSeconds(4)); Assert.Single(f.Gateway.Reports);
        var bootstrap = Assert.Single(f.Gateway.Requests, r => r.Path.EndsWith("workers/bootstrap")).Body;
        Assert.Equal("instance", FakeGateway.Value(bootstrap, "instanceId")!.Value<string>());
        Assert.Equal("1.2", FakeGateway.Value(bootstrap, "workerVersion")!.Value<string>());
        Assert.Equal("test", FakeGateway.Value(bootstrap, "environment")!.Value<string>());
        Assert.Equal("eu", FakeGateway.Value(bootstrap, "metadata")!["region"]!.Value<string>());
        var shutdown = Assert.Single(f.Gateway.Requests, r => r.Path.EndsWith("workers/shutdown")).Body;
        Assert.False(string.IsNullOrEmpty(FakeGateway.Value(shutdown, "reason")!.Value<string>()));
    }

    [Fact]
    public async Task DrainDeadline_StopsEvenWhenHandlerIgnoresCancellation_WithoutLateReport()
    {
        using var f = new HttpFixture(); var handler = new GatedHandler(); f.Runner.RegisterHandler("test", handler); f.PullOnce();
        using var stop = new CancellationTokenSource(); var running = f.Runner.StartAsync(stop.Token);
        var context = await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(2)); stop.Cancel();
        await running.WaitAsync(TimeSpan.FromSeconds(3)); Assert.True(context!.GetCancellationToken().IsCancellationRequested);
        Assert.Empty(f.Gateway.Reports); Assert.True(FakeGateway.Value(Assert.Single(f.Gateway.Acks), "requeue")!.Value<bool>());
        handler.Finish.SetResult(StageResult.Success("late")); await Task.Delay(50); Assert.Empty(f.Gateway.Reports);
    }
}