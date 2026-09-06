using System.Net;
using System.Text;
using System.Text.Json;
using PipelogiqSDK.Api;
using PipelogiqSDK.Contracts;

using Xunit;

namespace PipelogiqSDK.Tests.Api;

public sealed class PipelogiqApiClientHttpTransportTests
{
    [Fact]
    public async Task PullJobAsync_SendsTheLongPollAndReturnsTheStageJob()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""
        {
          "token": "6f9b-token",
          "queue": "app_12_CapturePaymentHandler_StageNext",
          "messageId": "msg-1",
          "payload": {
            "appId": 12,
            "pipelineId": 273,
            "stageId": 81,
            "executionId": "exec-1",
            "attempt": 2,
            "timeoutSeconds": 120,
            "stageHandlerName": "CapturePaymentHandler",
            "input": "{\"orderId\":8891}",
            "traceparent": "00-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa-bbbbbbbbbbbbbbbb-01"
          }
        }
        """));
        var client = new PipelogiqApiClient("https://pipelogiq.test", "api-key-value", handler);

        var job = await client.PullJobAsync(
            "app_12_CapturePaymentHandler_StageNext", 20, "session-token");

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/jobs/pull", request.PathAndQuery);
        Assert.Contains("session-token", request.GetHeaderValues("X-Worker-Session"));

        // The SDK serialises PascalCase; the server matches JSON fields
        // case-insensitively. Asserting on the real wire format keeps this test
        // honest about what actually goes over the socket.
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal(
            "app_12_CapturePaymentHandler_StageNext",
            body.RootElement.GetProperty("Queue").GetString());
        Assert.Equal(20, body.RootElement.GetProperty("WaitSeconds").GetInt32());

        Assert.NotNull(job);
        Assert.Equal("6f9b-token", job!.Token);
        Assert.Equal(81, job.Payload.StageId);
        Assert.Equal("exec-1", job.Payload.ExecutionId);
        Assert.Equal(2, job.Payload.Attempt);
        Assert.Equal(120, job.Payload.TimeoutSeconds);
        Assert.Equal("CapturePaymentHandler", job.Payload.StageHandlerName);
    }

    [Fact]
    public async Task PullJobAsync_EmptyQueueIsNullRatherThanAnError()
    {
        // 204 is the normal idle answer in a polling loop, not a failure.
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var client = new PipelogiqApiClient("https://pipelogiq.test", "api-key-value", handler);

        var job = await client.PullJobAsync("app_12_H_StageNext", 20, "session-token");

        Assert.Null(job);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(21)]
    public async Task PullJobAsync_WaitSecondsOutsideTheServerRange_IsRejectedLocally(int waitSeconds)
    {
        var handler = new RecordingHandler(_ => JsonResponse("{}"));
        var client = new PipelogiqApiClient("https://pipelogiq.test", "api-key-value", handler);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => client.PullJobAsync("app_12_H_StageNext", waitSeconds, "session-token"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AckJobAsync_SendsTheTokenAndRequeueFlag()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""{"status":"ok"}"""));
        var client = new PipelogiqApiClient("https://pipelogiq.test", "api-key-value", handler);

        await client.AckJobAsync("6f9b-token", requeue: true);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/jobs/ack", request.PathAndQuery);

        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal("6f9b-token", body.RootElement.GetProperty("Token").GetString());
        Assert.True(body.RootElement.GetProperty("Requeue").GetBoolean());
    }

    [Fact]
    public async Task AckJobAsync_DefaultsToAcknowledging()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""{"status":"ok"}"""));
        var client = new PipelogiqApiClient("https://pipelogiq.test", "api-key-value", handler);

        await client.AckJobAsync("6f9b-token");

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        Assert.False(body.RootElement.GetProperty("Requeue").GetBoolean());
    }

    [Fact]
    public async Task PostStageResultAsync_PostsToTheStageRouteWithTheFencingFields()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""
        {"accepted": true, "stageId": 81, "executionId": "exec-1"}
        """));
        var client = new PipelogiqApiClient("https://pipelogiq.test", "api-key-value", handler);

        var accepted = await client.PostStageResultAsync(
            new StageResultDto
            {
                PipelineId = 273,
                StageId = 81,
                ExecutionId = "exec-1",
                Attempt = 2,
                IsSuccess = false,
                Result = "Stripe reports the checkout is still open.",
                ErrorCode = StageErrorCodes.UpstreamError,
                Retryable = true,
            },
            "session-token");

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/stages/81/result", request.PathAndQuery);
        Assert.Contains("session-token", request.GetHeaderValues("X-Worker-Session"));
        Assert.Contains("api-key-value", request.GetHeaderValues("X-API-Key"));

        using var body = JsonDocument.Parse(request.Body);
        var root = body.RootElement;
        // executionId and attempt are what the consumer fences on: losing either
        // would let a stale result overwrite a newer execution.
        Assert.Equal("exec-1", root.GetProperty("ExecutionId").GetString());
        Assert.Equal(2, root.GetProperty("Attempt").GetInt32());
        Assert.Equal(81, root.GetProperty("StageId").GetInt32());
        Assert.Equal(273, root.GetProperty("PipelineId").GetInt32());
        Assert.False(root.GetProperty("IsSuccess").GetBoolean());
        Assert.Equal(StageErrorCodes.UpstreamError, root.GetProperty("ErrorCode").GetString());
        // Retryable carries an explicit lowercase [JsonProperty], unlike its
        // neighbours; the server matches either way.
        Assert.True(root.GetProperty("retryable").GetBoolean());

        Assert.True(accepted.Accepted);
        Assert.Equal(81, accepted.StageId);
    }

    [Fact]
    public async Task PostStageResultAsync_WithoutAnExecutionId_IsRejectedLocally()
    {
        // The server answers 400; failing here keeps a bug from looking like a
        // transport problem in the worker's logs.
        var handler = new RecordingHandler(_ => JsonResponse("{}"));
        var client = new PipelogiqApiClient("https://pipelogiq.test", "api-key-value", handler);

        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => client.PostStageResultAsync(
                new StageResultDto { StageId = 81, IsSuccess = true },
                "session-token"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task WorkerProtocolCalls_RequireASessionToken()
    {
        var handler = new RecordingHandler(_ => JsonResponse("{}"));
        var client = new PipelogiqApiClient("https://pipelogiq.test", "api-key-value", handler);

        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => client.PullJobAsync("app_12_H_StageNext", 0, "  "));
        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => client.PostStageResultAsync(
                new StageResultDto { StageId = 81, ExecutionId = "exec-1" }, "  "));
        Assert.Empty(handler.Requests);
    }

    /// <summary>
    /// The server decodes this body into its own stage_result message. The SDK's
    /// DTO carries fields that message does not declare — tracing metadata and
    /// the idempotency key — so this test records exactly what goes over the
    /// wire. The server must tolerate them; a strict decoder there would couple
    /// every SDK version to a server version.
    /// </summary>
    [Fact]
    public async Task PostStageResultAsync_WireFormatIsRecordedForTheServerContract()
    {
        var handler = new RecordingHandler(_ => JsonResponse("""{"accepted":true,"stageId":81}"""));
        var client = new PipelogiqApiClient("https://pipelogiq.test", "api-key-value", handler);

        await client.PostStageResultAsync(
            new StageResultDto
            {
                StageId = 81,
                ExecutionId = "exec-1",
                Attempt = 1,
                IsSuccess = true,
                Result = "{}",
                IdempotencyKey = "order-8891",
                TimeoutSeconds = 120,
                Traceparent = "00-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa-bbbbbbbbbbbbbbbb-01",
            },
            "session-token");

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        var names = body.RootElement.EnumerateObject().Select(property => property.Name).ToList();

        foreach (var required in new[] { "StageId", "ExecutionId", "Attempt", "IsSuccess", "Result" })
            Assert.Contains(required, names);

        // These are the fields the server's message does not declare.
        foreach (var extra in new[] { "IdempotencyKey", "TimeoutSeconds", "Traceparent" })
            Assert.Contains(extra, names);
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content == null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri?.PathAndQuery ?? string.Empty,
                body,
                request.Headers.ToDictionary(
                    header => header.Key,
                    header => header.Value.ToArray(),
                    StringComparer.OrdinalIgnoreCase)));
            return responseFactory(request);
        }
    }

    private sealed record RecordedRequest(
        HttpMethod Method,
        string PathAndQuery,
        string Body,
        IReadOnlyDictionary<string, string[]> Headers)
    {
        public IReadOnlyList<string> GetHeaderValues(string name)
            => Headers.TryGetValue(name, out var values) ? values : [];
    }
}
