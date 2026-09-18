using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PipelogiqSDK.Agent.Configuration;
using PipelogiqSDK.Agent.Telegram;
using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.Agent;
using PipelogiqSDK.Agent.Models;

using Xunit;

namespace PipelogiqSDK.Tests.Agent;

/// <summary>
/// Covers Telegram channel update handling and command failure behavior.
/// </summary>
public sealed class TelegramAgentChannelHostedServiceTests
{
    /// <summary>
    /// Conflicting stage approvals should reply with a non-fatal conflict message.
    /// </summary>
    [Fact]
    public async Task HandleUpdateSafelyAsync_ApproveConflict_SendsConflictMessage()
    {
        var telegramHandler = new RecordingTelegramHandler();
        var service = CreateService(
            telegramHandler,
            new PipelogiqRunnerOptions
            {
                ApiUrl = "https://api.example.com",
                ApiKey = "sdk-key"
            },
            new ApprovalApiHandler(BoundPipeline(), HttpStatusCode.Conflict));

        await service.HandleUpdateSafelyAsync(
            new TelegramUpdate
            {
                UpdateId = 1001,
                Message = CreateMessage("/approve 10:42")
            },
            CancellationToken.None);

        Assert.Single(telegramHandler.SentMessages);
        Assert.Contains(
            "Stage 42 is no longer waiting for approval",
            telegramHandler.SentMessages[0],
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Unexpected message processing failures should be contained to the current update.
    /// </summary>
    [Fact]
    public async Task HandleUpdateSafelyAsync_PipelineStartFailure_SendsGenericFailureMessage()
    {
        var telegramHandler = new RecordingTelegramHandler();
        var service = CreateService(
            telegramHandler,
            new PipelogiqRunnerOptions
            {
                ApiUrl = string.Empty,
                ApiKey = "sdk-key"
            },
            new StaticResponseHandler(HttpStatusCode.NoContent));

        await service.HandleUpdateSafelyAsync(
            new TelegramUpdate
            {
                UpdateId = 1002,
                Message = CreateMessage("run the job")
            },
            CancellationToken.None);

        Assert.Single(telegramHandler.SentMessages);
        Assert.Equal(
            "Request failed while processing the message. Check worker logs and try again.",
            telegramHandler.SentMessages[0]);
    }

    [Theory]
    [InlineData("chat")]
    [InlineData("user")]
    [InlineData("route")]
    [InlineData("missing")]
    [InlineData("redacted")]
    [InlineData("duplicate")]
    [InlineData("not-waiting")]
    [InlineData("wrong-handler")]
    [InlineData("wrong-pipeline")]
    public async Task Approve_RequiresPersistedChatUserRouteAndWaitingAgentStage(string mismatch)
    {
        var pipeline = BoundPipeline();
        var message = CreateMessage("/approve 10:42");
        switch (mismatch)
        {
            case "chat": message.Chat!.Id++; break;
            case "user": message.From!.Id++; break;
            case "route": pipeline.PipelineContextItems![0].Value = JsonSerializer.Serialize(AgentReplyTarget.Telegram(999)); break;
            case "missing": pipeline.PipelineContextItems!.RemoveAt(2); break;
            case "redacted": pipeline.PipelineContextItems![2].IsSensitive = true; break;
            case "duplicate": pipeline.PipelineContextItems!.Add(pipeline.PipelineContextItems[2]); break;
            case "not-waiting": pipeline.Stages![0].Status = "Completed"; break;
            case "wrong-handler": pipeline.Stages![0].StageHandlerName = "Other"; break;
            case "wrong-pipeline": pipeline.Stages![0].PipelineId = 99; break;
        }
        var telegram = new RecordingTelegramHandler();
        var api = new ApprovalApiHandler(pipeline, HttpStatusCode.OK);
        var service = CreateService(telegram, new PipelogiqRunnerOptions { ApiKey = "test" }, api);
        await service.HandleUpdateSafelyAsync(new TelegramUpdate { Message = message }, default);
        Assert.Equal(0, api.ResumeCalls);
        Assert.Contains("another user or chat", Assert.Single(telegram.SentMessages));
    }

    [Fact]
    public async Task Approve_ValidBindingCallsResumeOnce_AndBareIdNeverCallsApi()
    {
        var telegram = new RecordingTelegramHandler();
        var api = new ApprovalApiHandler(BoundPipeline(), HttpStatusCode.OK);
        var service = CreateService(telegram, new PipelogiqRunnerOptions { ApiKey = "test" }, api);
        await service.HandleUpdateSafelyAsync(new TelegramUpdate { Message = CreateMessage("/approve 42") }, default);
        Assert.Equal(0, api.GetCalls);
        await service.HandleUpdateSafelyAsync(new TelegramUpdate { Message = CreateMessage("/approve 10:42") }, default);
        Assert.Equal(1, api.ResumeCalls);
    }

    private static PipelineResponse BoundPipeline() => new()
    {
        Id = 10,
        Stages = [new StageDto { Id = 42, PipelineId = 10, Name = "agent:confirm", StageHandlerName = AgentConstants.ConfirmationHandlerName, Status = "WaitingForApproval" }],
        PipelineContextItems =
        [
            new ContextItem { Key = AgentConstants.ReplyTarget, Value = JsonSerializer.Serialize(AgentReplyTarget.Telegram(123456)), ValueType = "test" },
            new ContextItem { Key = "telegramChatId", Value = "123456", ValueType = "test" },
            new ContextItem { Key = "telegramUserId", Value = "789", ValueType = "test" },
        ]
    };

    private sealed class ApprovalApiHandler(PipelineResponse pipeline, HttpStatusCode resumeStatus) : HttpMessageHandler
    {
        public int GetCalls { get; private set; }
        public int ResumeCalls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
            {
                GetCalls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(pipeline), Encoding.UTF8, "application/json") });
            }
            ResumeCalls++;
            return Task.FromResult(new HttpResponseMessage(resumeStatus) { Content = new StringContent("{}", Encoding.UTF8, "application/json") });
        }
    }

    private static TelegramAgentChannelHostedService CreateService(
        RecordingTelegramHandler telegramHandler,
        PipelogiqRunnerOptions runnerOptions,
        HttpMessageHandler apiHandler)
    {
        var telegramClient = new TelegramBotClient(
            new StaticHttpClientFactory(new HttpClient(telegramHandler)
            {
                BaseAddress = new Uri("https://api.telegram.org/bot123:abc/")
            }),
            new TelegramAgentChannelOptions
            {
                TelegramBotToken = "123:abc"
            },
            NullLogger<TelegramBotClient>.Instance);

        var apiClient = new PipelogiqApiClient("https://api.example.com", "sdk-key", apiHandler);

        return new TelegramAgentChannelHostedService(
            new TelegramAgentChannelOptions
            {
                TelegramBotToken = "123:abc"
            },
            runnerOptions,
            telegramClient,
            apiClient,
            NullLogger<TelegramAgentChannelHostedService>.Instance);
    }

    private static TelegramMessage CreateMessage(string text)
    {
        return new TelegramMessage
        {
            MessageId = 77,
            Text = text,
            Chat = new TelegramChat
            {
                Id = 123456
            },
            From = new TelegramUser
            {
                Id = 789,
                IsBot = false,
                Username = "tester"
            }
        };
    }

    private sealed class StaticHttpClientFactory(HttpClient httpClient) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => httpClient;
    }

    private sealed class RecordingTelegramHandler : HttpMessageHandler
    {
        public List<string> SentMessages { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var payload = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(payload);

            if (document.RootElement.TryGetProperty("text", out var text))
                SentMessages.Add(text.GetString() ?? string.Empty);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"ok":true,"result":{"message_id":1}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        }
    }

    private sealed class StaticResponseHandler(
        HttpStatusCode statusCode,
        string? responseBody = null,
        string mediaType = "application/json") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(statusCode);
            if (responseBody != null)
            {
                response.Content = new StringContent(responseBody, Encoding.UTF8, mediaType);
            }

            return Task.FromResult(response);
        }
    }
}