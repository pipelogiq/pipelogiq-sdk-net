using System.Collections.Concurrent;
using System.Net;
using System.Reflection;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Newtonsoft.Json.Linq;

using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.Execution;
using PipelogiqSDK.Http.Runner;
using PipelogiqSDK.StageHelper;

namespace Pipelogiq.Sdk.Runtime.Tests;

internal sealed class FakeGateway : HttpMessageHandler
{
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Pull;
    internal Func<int, CancellationToken, Task<HttpResponseMessage>>? Acquire;
    internal Func<int, CancellationToken, Task<HttpResponseMessage>>? Renew;
    internal Func<int, CancellationToken, Task<HttpResponseMessage>>? Report;
    internal WorkerBootstrapResponse Bootstrap = new()
    {
        WorkerId = "worker",
        WorkerSessionToken = "session",
        Application = new() { AppId = "app" },
        Queues = new() { StageNextPattern = "{appId}_{handler}_StageNext" },
        Heartbeat = new() { IntervalSec = 1 }
    };
    internal readonly ConcurrentQueue<JObject> Reports = new();
    internal readonly ConcurrentQueue<JObject> Acks = new();
    internal readonly ConcurrentQueue<(string Path, JObject Body)> Requests = new();
    internal int Acquisitions, Renewals, ReportCount;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        var body = request.Content is null ? new JObject() : JObject.Parse(await request.Content.ReadAsStringAsync(ct));
        Requests.Enqueue((path, body));
        if (path.EndsWith("workers/bootstrap")) return Json(Bootstrap);
        if (path.EndsWith("jobs/pull"))
        {
            if (Pull is not null) return await Pull(request, ct);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct); throw new InvalidOperationException();
        }
        if (path.EndsWith("lease/acquire")) { var n = Interlocked.Increment(ref Acquisitions); return Acquire is null ? Lease() : await Acquire(n, ct); }
        if (path.EndsWith("lease/renew")) { var n = Interlocked.Increment(ref Renewals); return Renew is null ? Lease() : await Renew(n, ct); }
        if (path.EndsWith("/result")) { Reports.Enqueue(body); var n = Interlocked.Increment(ref ReportCount); return Report is null ? Json(new { accepted = true }, HttpStatusCode.Accepted) : await Report(n, ct); }
        if (path.EndsWith("jobs/ack")) Acks.Enqueue(body);
        return Json(new { });
    }
    internal static HttpResponseMessage Lease(double seconds = 60, bool acquired = true) => Json(new { acquired, attempt = 1, leaseExpiresAt = DateTimeOffset.UtcNow.AddSeconds(seconds) });
    internal static HttpResponseMessage Json(object value, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(Newtonsoft.Json.JsonConvert.SerializeObject(value)) };
    internal static JToken? Value(JObject obj, string key) => obj.GetValue(key, StringComparison.OrdinalIgnoreCase);
}

internal sealed class HttpFixture : IDisposable
{
    internal readonly FakeGateway Gateway = new();
    internal readonly PipelogiqRunnerOptions Options = new() { ApiKey = "test", ApiUrl = "http://fake", DrainGracePeriod = TimeSpan.FromMilliseconds(200) };
    private readonly ServiceProvider _provider = new ServiceCollection().BuildServiceProvider();
    private readonly HttpClient _http;
    internal HttpPipelineRunner Runner { get; }
    internal HttpFixture()
    {
        _http = new HttpClient(Gateway);
        Runner = new(new PipelogiqApiClient(_http, Options), Options, NullLogger<HttpPipelineRunner>.Instance, new StageExecutor(_provider));
        Private.Set(Runner, "_workerId", "worker"); Private.Set(Runner, "_workerSessionToken", "session");
    }
    internal Task Process(StageNextDto? stage = null, CancellationToken ct = default, CancellationTokenSource? session = null)
        => Private.Call(Runner, "ProcessJobAsync", new PullJobResponse { Token = "delivery", Payload = stage ?? Stage() }, ct, session);
    internal static StageNextDto Stage() => new() { StageId = 42, PipelineId = 100, ExecutionId = "execution", Attempt = 1, StageHandlerName = "test" };
    internal void PullOnce(StageNextDto? stage = null)
    {
        var count = 0;
        Gateway.Pull = async (_, ct) =>
        {
            if (Interlocked.Increment(ref count) == 1) return FakeGateway.Json(new PullJobResponse { Token = "delivery", Payload = stage ?? Stage() });
            await Task.Delay(Timeout.InfiniteTimeSpan, ct); throw new InvalidOperationException();
        };
    }
    public void Dispose() { _http.Dispose(); _provider.Dispose(); }
}

internal static class Private
{
    internal static void Set(object obj, string name, object? value) => obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(obj, value);
    internal static T Get<T>(object obj, string name) => (T)obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(obj)!;
    internal static object? Invoke(object obj, string name, params object?[] args) => obj.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(obj, args);
    internal static Task Call(object obj, string name, params object?[] args) => (Task)Invoke(obj, name, args)!;
}

internal sealed class TestHandler(Func<IStageContext?, Task<IStageResult>> run) : IStageHandler
{
    internal int Calls;
    public Task<IStageResult> ExecuteAsync(IStageContext? context = null) { Interlocked.Increment(ref Calls); return run(context); }
    internal static TestHandler Success() => new(_ => Task.FromResult<IStageResult>(StageResult.Success("ok")));
}

internal sealed class GatedHandler : IStageHandler
{
    internal readonly TaskCompletionSource<IStageContext?> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly TaskCompletionSource<IStageResult> Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<IStageResult> ExecuteAsync(IStageContext? context = null) { Started.TrySetResult(context); return Finish.Task; }
}

internal sealed class ConcurrentHandler : IStageHandler
{
    internal readonly SemaphoreSlim Completions = new(0);
    internal readonly ConcurrentQueue<IStageContext> Contexts = new();
    internal int Calls;

    public async Task<IStageResult> ExecuteAsync(IStageContext? context = null)
    {
        Contexts.Enqueue(context!);
        Interlocked.Increment(ref Calls);
        await Completions.WaitAsync(context!.GetCancellationToken());
        return StageResult.Success("completed");
    }
}
