using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Api;
using PipelogiqSDK.Builders;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;

using Xunit;

namespace PipelogiqSDK.Tests.Api;

public sealed class ApiHardeningTests
{
    private static PipelogiqRunnerOptions Options(string key = "key-A") => new() { ApiUrl = "https://pipelogiq.test", ApiKey = key };

    [Fact]
    public async Task SharedClientAndLegacyGlobalTokenCannotOverrideInstanceAuthentication()
    {
        var handler = new Recorder();
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Add("X-API-Key", "unrelated-default");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "unrelated-bearer");
#pragma warning disable CS0618
        new ServiceCollection().AddPipelogiqToken("legacy-builder-only");
#pragma warning restore CS0618
        using var first = new PipelogiqApiClient(http, Options());
        using var second = new PipelogiqApiClient(http, Options("key-B"));
        await Task.WhenAll(first.GetScheduleAsync("one"), second.GetScheduleAsync("two"));
        Assert.Equal(new[] { "key-A", "key-B" }, handler.Requests.Select(r => r.ApiKey).Order().ToArray());
        Assert.All(handler.Requests, request => Assert.True(string.IsNullOrEmpty(request.Authorization)));
        Assert.Equal("unrelated-default", Assert.Single(http.DefaultRequestHeaders.GetValues("X-API-Key")));
        Assert.Equal("unrelated-bearer", http.DefaultRequestHeaders.Authorization.Parameter);
        first.Dispose();
        await second.GetScheduleAsync("still-alive");
        Assert.False(handler.Disposed);
    }

    [Fact]
    public async Task ScheduleApiKeyOverrideIsRequestScoped()
    {
        var handler = new Recorder();
        using var client = new PipelogiqApiClient("https://pipelogiq.test", "key-A", handler);
        var schedule = ScheduleBuilder.Create("daily", Options()).Cron("@daily").WithAction("work", "Handler").SetApiKey("key-B");
        ReplaceClient(schedule, client);
        await schedule.ApplyAsync();
        await client.GetScheduleAsync("daily");
        Assert.Equal("key-B", handler.Requests[0].ApiKey);
        Assert.Equal("key-A", handler.Requests[1].ApiKey);
        Assert.DoesNotContain("key-B", handler.Requests[0].Body.GetRawText());
    }

    [Fact]
    public void OwnedClientDisposesItsHandler()
    {
        var handler = new Recorder();
        new PipelogiqApiClient("https://pipelogiq.test", "key-A", handler).Dispose();
        Assert.True(handler.Disposed);
    }

    [Fact]
    public async Task LongPollAddsItsWaitToTheConfiguredBudget()
    {
        var options = Options();
        options.ApiTimeout = TimeSpan.FromMilliseconds(30);
        using var http = new HttpClient(new LongPollBudgetHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        using var client = new PipelogiqApiClient(http, options);
        Assert.Null(await client.PullJobAsync("app_1_Handler_StageNext", 20, "session").WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetScheduleAsync("daily").WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task CallerCancellationStillCancelsALongPoll()
    {
        using var http = new HttpClient(new DelayHandler(Timeout.InfiniteTimeSpan)) { Timeout = Timeout.InfiniteTimeSpan };
        using var client = new PipelogiqApiClient(http, Options());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.PullJobAsync("app_1_Handler_StageNext", 20, "session", cancellation.Token).WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task HttpErrorsKeepStatusWithoutLoggingResponseSecrets()
    {
        using var http = new HttpClient(new ErrorHandler());
        using var client = new PipelogiqApiClient(http, Options());
        var error = await Assert.ThrowsAsync<PipelogiqApiException>(() => client.GetScheduleAsync("daily"));
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.DoesNotContain("private-token", error.Message);
        Assert.Contains("private-token", error.ResponseBody);
        Assert.Equal(8192, error.ResponseBody.Length);
    }

    [Fact]
    public async Task ResultNormalizesAppendedInputWithoutMutatingCaller()
    {
        var handler = new Recorder();
        using var client = new PipelogiqApiClient("https://pipelogiq.test", "key-A", handler);
        var input = new { amount = 42 };
        var result = new StageResultDto
        {
            StageId = 1,
            ExecutionId = "execution",
            Attempt = 2,
            Retryable = false,
            AppendedStages = [new StageInfo { StageName = "next", StageHandlerName = "Handler", Input = input }],
            ContextItems = [new ContextItem { Key = "removed", Value = "", ValueType = "", IsDeleted = true, IsSensitive = true }]
        };
        await client.PostStageResultAsync(result, "session");
        var body = handler.Requests.Single().Body;
        Assert.Equal("{\"amount\":42}", body.GetProperty("AppendedStages")[0].GetProperty("Input").GetString());
        Assert.True(body.GetProperty("ContextItems")[0].GetProperty("isDeleted").GetBoolean());
        Assert.True(body.GetProperty("ContextItems")[0].GetProperty("isSensitive").GetBoolean());
        Assert.False(body.GetProperty("retryable").GetBoolean());
        Assert.Same(input, result.AppendedStages[0].Input);
    }

    [Fact]
    public async Task AllApiOperationsEmitServerCompatibleRequestFixtures()
    {
        var handler = new Recorder();
        using var client = new PipelogiqApiClient("https://pipelogiq.test", "key-A", handler);
        var pipeline = new PipelineDto
        {
            Id = 7,
            CreatedAt = DateTime.UtcNow,
            ApiKey = "key-A",
            Name = "wire-test",
            IdempotencyKey = "once",
            Stages = [new StageInfo { StageId = 8, PipelineId = 7, StageName = "work", StageHandlerName = "Handler", Input = new { amount = 42 },
                Options = new StageOptions { MaxRetries = 2, RunNextIfFailed = false, Jitter = false, RetryOnErrorCodes = ["TIMEOUT"] } }],
            PipelineContextItems = [new ContextItem { Key = "private", Value = "\"secret\"", ValueType = "System.String", IsSensitive = true }]
        };
        await client.PostPipelineAsync(pipeline);
        await client.PostIdempotentPipelineAsync(pipeline);
        await client.PostEventAsync(pipeline);
        await client.PostLogAsync(new LogDto { ApiKey = "key-A", Message = "hello", LogLevel = "Information" });
        await client.PostWorkerBootstrapAsync(new WorkerBootstrapRequest { WorkerName = "worker", SupportedHandlers = ["Handler"] });
        await client.PostWorkerHeartbeatAsync("session", new WorkerHeartbeatRequest { WorkerId = "worker", State = "ready" });
        await client.PostWorkerEventAsync("session", new WorkerEventRequest { WorkerId = "worker", Events = [new WorkerEventItem { EventType = "ready", Message = "ready" }] });
        await client.PostWorkerShutdownAsync("session", new WorkerShutdownRequest { WorkerId = "worker", Reason = "stopping" });
        await client.AppendAgentStagesAsync(1, new AppendStagesRequest { Stages = pipeline.Stages });
        await client.GetPipelineAsync(1);
        await client.GetPipelineByIdempotencyKeyAsync("once");
        await client.CancelPipelineAsync(1);
        await client.AcquireStageLeaseAsync(1, "execution", "worker", "session");
        await client.RenewStageLeaseAsync(1, "execution", "worker", "session");
        await client.ResumeStageApprovalAsync(1, false, "denied");
        await client.PullJobAsync("app_1_Handler_StageNext", 20, "session");
        await client.AckJobAsync("delivery");
        await client.PostStageResultAsync(new StageResultDto { StageId = 1, ExecutionId = "execution", Attempt = 1, IsSuccess = true, AppendedStages = pipeline.Stages }, "session");
        await client.PutScheduleAsync("daily", new ScheduleUpsertRequest { Kind = "Cron", CronExpression = "@daily", Definition = pipeline });
        await client.GetScheduleAsync("daily");
        await client.ListSchedulesAsync(ScheduleStatus.Active, "cursor", 10);
        await client.ListScheduleRunsAsync("daily", "cursor", 10);
        await client.PauseScheduleAsync("daily");
        await client.ResumeScheduleAsync("daily");
        await client.ArchiveScheduleAsync("daily");
        await client.TriggerScheduleAsync("daily", new { amount = 42 });
        Assert.Equal(26, handler.Requests.Count);
        foreach (var request in handler.Requests.Where(r => r.Path is "/pipelines" or "/pipelines/idempotent"))
        {
            Assert.False(request.Body.TryGetProperty("Id", out _));
            Assert.False(request.Body.GetProperty("Stages")[0].TryGetProperty("StageId", out _));
            Assert.Equal(JsonValueKind.String, request.Body.GetProperty("Stages")[0].GetProperty("Input").ValueKind);
        }
        var schedule = handler.Requests.Single(r => r.Method == "PUT").Body.GetProperty("Definition");
        Assert.False(schedule.TryGetProperty("ApiKey", out _));
        Assert.False(schedule.TryGetProperty("idempotencyKey", out _));
        var export = Environment.GetEnvironmentVariable("PIPELOGIQ_SDK_CONTRACT_FIXTURE");
        if (!string.IsNullOrWhiteSpace(export))
            await File.WriteAllTextAsync(export, JsonSerializer.Serialize(handler.Requests, new JsonSerializerOptions { WriteIndented = true }));
    }

    [Fact]
    public async Task LegacyBodiesUseTheInstanceKeyWithoutChangingCallerDtos()
    {
        var handler = new Recorder();
        using var client = new PipelogiqApiClient("https://pipelogiq.test", "key-A", handler);
        var pipeline = new PipelineDto { Name = "pipeline", Stages = [] };
        var log = new LogDto { Message = "log" };
        await client.PostPipelineAsync(pipeline);
        await client.PostLogAsync(log);
        Assert.All(handler.Requests, request => Assert.Equal("key-A", request.Body.GetProperty("ApiKey").GetString()));
        Assert.Null(pipeline.ApiKey);
        Assert.Null(log.ApiKey);
    }

    [Fact]
    public void LabelDtosAliasLegacyStorageAndDoNotAddWireFields()
    {
        var pipeline = new PipelineDto { Labels = [new LabelDto { Key = "workflow", Value = "invoice" }] };
        Assert.Equal("invoice", Assert.Single(pipeline.PipelineKeywords!).Value);
        Assert.Equal("invoice", Assert.Single(pipeline.Labels!).Value);
        var json = SdkJsonSerializer.Serialize(pipeline);
        Assert.Contains("PipelineKeywords", json);
        Assert.DoesNotContain("Labels", json);
        pipeline.PipelineKeywords![0].Value = "updated";
        Assert.Equal("updated", pipeline.Labels![0].Value);
    }

    [Fact]
    public async Task InvalidLimitsAndRejectionWithoutReasonNeverSendARequest()
    {
        var handler = new Recorder();
        using var client = new PipelogiqApiClient("https://pipelogiq.test", "key-A", handler);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ListSchedulesAsync(limit: 201));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ListScheduleRunsAsync("daily", limit: 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ListSchedulesAsync((ScheduleStatus)99));
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.ResumeStageApprovalAsync(1, false));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ResumeStageApprovalAsync(1, false, " "));
        Assert.Empty(handler.Requests);
    }

    private static void ReplaceClient<T>(MetadataBuilder<T> builder, PipelogiqApiClient client) where T : MetadataBuilder<T>
        => typeof(MetadataBuilder<T>).GetField("ApiClient", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(builder, client);

    private sealed class Recorder : HttpMessageHandler
    {
        public List<Request> Requests { get; } = [];
        public bool Disposed { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? "{}" : await request.Content.ReadAsStringAsync(ct);
            var record = new Request(request.Method.Method, request.RequestUri!.PathAndQuery, JsonDocument.Parse(body).RootElement.Clone(),
                string.Join("|", request.Headers.GetValues("X-API-Key")), request.Headers.Authorization?.ToString());
            lock (Requests) Requests.Add(record);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri.AbsolutePath == "/pipelines/idempotent" ? "{\"pipeline\":{\"id\":1},\"created\":true}" : "{}") };
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
    private sealed record Request(string Method, string Path, JsonElement Body, string ApiKey, string? Authorization);
    private sealed class LongPollBudgetHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            // Only pulls complete normally. Other requests must end through cancellation,
            // rather than racing two timers on a busy CI thread pool.
            var delay = request.RequestUri!.AbsolutePath.EndsWith("/jobs/pull", StringComparison.Ordinal)
                ? TimeSpan.FromMilliseconds(150) : Timeout.InfiniteTimeSpan;
            await Task.Delay(delay, ct);
            return new(HttpStatusCode.NoContent);
        }
    }

    private sealed class DelayHandler(TimeSpan delay) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { await Task.Delay(delay, ct); return new(HttpStatusCode.NoContent); }
    }
    private sealed class ErrorHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("private-token" + new string('x', 9000)) });
    }
}
