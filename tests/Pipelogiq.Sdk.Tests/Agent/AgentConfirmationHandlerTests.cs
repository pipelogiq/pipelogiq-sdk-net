using PipelogiqSDK.Agent.Handlers;
using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Contracts;

using Xunit;

namespace PipelogiqSDK.Tests.Agent;

public sealed class AgentConfirmationHandlerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_NewConfirmationNeverConsumesStalePipelineApproval(bool priorApproval)
    {
        var router = new DeliveredRouter();
        var context = new StageContext
        {
            PipelineId = 10,
            StageId = 20,
            Payload = new()
            {
                ["agent:approved"] = priorApproval,
                ["agent:approvalDecisionConsumed"] = true,
                ["agent:responderStageId"] = 777,
            }
        };
        var result = await new AgentConfirmationHandler(router).ExecuteAsync(new AgentConfirmationInput
        {
            PendingMutations = [new AgentToolCall { Tool = "updateOrder", Params = new() { ["id"] = 42 } }]
        }, context);
        Assert.True(result.IsWaitingForApproval);
        Assert.Null(result.NextStageId);
        Assert.Single(router.Notifications);
        Assert.False((bool)context.Payload["agent:approvalDecisionConsumed"]);
    }

    private sealed class DeliveredRouter : PipelogiqSDK.Agent.Services.IAgentNotificationRouter
    {
        public List<AgentNotification> Notifications { get; } = [];
        public Task<AgentNotificationDispatchResult> NotifyAsync(PipelogiqSDK.Abstractions.IStageContext? context, AgentNotification notification, CancellationToken ct = default)
        {
            Notifications.Add(notification);
            return Task.FromResult(new AgentNotificationDispatchResult { Delivered = true });
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithoutRoute_ReturnsErrorAndStoresPendingNotification()
    {
        var handler = new AgentConfirmationHandler(notificationRouter: null);
        var input = new AgentConfirmationInput
        {
            PendingMutations =
            [
                new AgentToolCall
                {
                    Tool = "updateOrder",
                    Params = new Dictionary<string, object?> { ["id"] = 42 },
                    ResultKey = "updateResult"
                }
            ]
        };

        var context = new StageContext
        {
            PipelineId = 1,
            StageId = 2,
            Payload = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        };

        var result = await handler.ExecuteAsync(input, context);

        Assert.False(result.IsSuccess);
        Assert.Contains("Unable to deliver confirmation request", result.Result, StringComparison.OrdinalIgnoreCase);
        var notification = Assert.IsType<AgentNotification>(context.Payload!["agent:pendingNotification"]);
        Assert.Equal("confirmation_required", notification.Type);
    }
}