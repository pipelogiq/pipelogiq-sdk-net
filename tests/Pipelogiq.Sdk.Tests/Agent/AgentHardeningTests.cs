using System.Net;
using System.Text.Json;

using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Agent;
using PipelogiqSDK.Agent.Configuration;
using PipelogiqSDK.Agent.Handlers;
using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Agent.Services;
using PipelogiqSDK.Api;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.Testing;

using Xunit;

namespace PipelogiqSDK.Tests.Agent;

public sealed class AgentHardeningTests
{
    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task RealHandlers_InferredMutationsCannotBypassPolicy(string method)
    {
        var tool = new Native();
        var policy = new Policy(ctx => !ctx.IsMutating);
        var observer = new Observer();
        var result = await AgentTestHarness.Create(o => o.RequireConfirmationForMutations = false)
            .WithNativeTool(Tool("write", method), tool).WithToolPolicy(policy).WithLifecycleObserver(observer)
            .WithScenario(s => s.ThenCallTool("write").ThenFinishWith("denied")).RunAsync("write");
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Empty(result.ToolCallsExecuted);
        Assert.Empty(tool.Parameters);
        Assert.True(Assert.Single(policy.Calls).IsMutating);
        var eventData = Assert.Single(observer.Tools);
        Assert.True(eventData.IsMutating);
        Assert.False(eventData.IsSuccess);
        Assert.Equal(403, eventData.HttpStatusCode);
    }

    [Fact]
    public async Task SerializedPlan_PreservesWriteThenReadOrderAndResolvesNestedReferencesBeforePolicy()
    {
        var write = new Native(_ => AgentToolOutput.Success("{\"id\":42,\"name\":\"found\"}"));
        var read = new Native();
        var policy = new Policy(_ => true);
        var result = await AgentTestHarness.Create(o => { o.UseReActMode = false; o.RequireConfirmationForMutations = false; })
            .WithNativeTool(Tool("write", "POST"), write).WithNativeTool(Tool("read", "GET"), read).WithToolPolicy(policy)
            .WithScenario(s => s.WithPlan(new AgentToolCall { Tool = "write", ResultKey = "created" },
                new AgentToolCall { Tool = "read", Params = new() { ["id"] = "{{ref:created.id}}", ["nested"] = new { values = new[] { "{{ref:created.name}}" } } } })
                .WithSynthesizedResponse("done")).RunAsync("create then read");
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(new[] { "write", "read" }, result.ToolCallsExecuted);
        Assert.Equal("42", policy.Calls[1].Parameters["id"]!.ToString());
        Assert.DoesNotContain("{{ref:", JsonSerializer.Serialize(Assert.Single(read.Parameters)));
        Assert.Contains("found", JsonSerializer.Serialize(read.Parameters[0]));
    }

    [Fact]
    public async Task MissingSerializedReferenceFailsWithoutInvokingToolOrPolicy()
    {
        var native = new Native();
        var policy = new Policy(_ => true);
        var result = await AgentTestHarness.Create(o => o.RequireConfirmationForMutations = false)
            .WithNativeTool(Tool("read", "GET"), native).WithToolPolicy(policy)
            .WithScenario(s => s.ThenCallTool("read", new { id = "{{ref:missing.id}}" }).ThenFinishWith("cannot resolve"))
            .RunAsync("read");
        Assert.Empty(native.Parameters);
        Assert.Empty(policy.Calls);
        Assert.Contains("could not be resolved", Assert.Single(result.GetContextValue<List<AgentToolResult>>(AgentConstants.ToolResults)!).ResponseBody);
    }

    [Fact]
    public async Task ConfirmationActuallyPauses_AndExplicitApprovalExecutesEveryApprovedMutationInOrder()
    {
        var observer = new Observer();
        var harness = AgentTestHarness.Create().WithNativeTool(Tool("first", "POST"), new Native())
            .WithNativeTool(Tool("second", "POST"), new Native()).WithLifecycleObserver(observer)
            .WithScenario(s => s.ThenRequestConfirmation(new AgentToolCall { Tool = "first" }, new AgentToolCall { Tool = "second" })
                .WithSynthesizedResponse("both done"));
        var waiting = await harness.RunAsync("write both");
        Assert.False(waiting.IsSuccess);
        Assert.True(waiting.IsWaitingForApproval);
        Assert.Empty(waiting.ToolCallsExecuted);
        Assert.Single(observer.Approvals);
        var approved = await harness.WithApprovalDecision(true).RunAsync("write both");
        Assert.True(approved.IsSuccess, approved.ErrorMessage);
        Assert.Equal(new[] { "first", "second" }, approved.ToolCallsExecuted);
        Assert.Equal("both done", approved.FinalResponse);
        Assert.Empty(approved.GetContextValue<List<AgentToolCall>>(AgentConstants.ApprovedMutations)!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rejection_ReachesRealResponderWithoutExecutingMutation(bool react)
    {
        var result = await AgentTestHarness.Create(o => { o.UseReActMode = react; o.RequireConfirmationForMutations = true; })
            .WithNativeTool(Tool("write", "POST"), new Native()).WithApprovalDecision(false, "cancelled by requester")
            .WithScenario(s => s.ThenCallTool("write").WithPlan(new AgentToolCall { Tool = "write" }))
            .RunAsync("write");
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("cancelled by requester", result.FinalResponse);
        Assert.Empty(result.ToolCallsExecuted);
        Assert.Equal(AgentConstants.ResponderHandlerName, result.StageResults.Last().HandlerName);
    }

    [Fact]
    public async Task ForcedHumanApproval_GoesThroughCriticFirst_WithFullMutationProposal()
    {
        var critic = new Critic(AgentCriticDecision.Approve);
        var result = await AgentTestHarness.Create(o => { o.Critic.Mode = AgentCriticMode.CriticOnMutating; o.RequireConfirmationForMutations = true; })
            .WithNativeTool(Tool("write", "POST"), new Native()).WithCritic(critic)
            .WithScenario(s => s.ThenCallTool("write", new { amount = 100 })).RunAsync("write");
        Assert.True(result.IsWaitingForApproval, result.ErrorMessage);
        var proposal = Assert.Single(critic.Proposals);
        Assert.Equal(AgentThinkAction.NeedConfirmation, proposal.Action);
        Assert.Equal("write", Assert.Single(proposal.MutationsToConfirm!).Tool);
        Assert.Contains("100", AgentCriticBase.BuildReviewUserMessage("write", [], proposal, []));
        Assert.Equal(new[] { AgentConstants.OrchestratorHandlerName, AgentConstants.ThinkHandlerName,
            AgentConstants.CriticHandlerName, AgentConstants.ConfirmationHandlerName }, result.StageResults.Select(x => x.HandlerName));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailClosedCritic_StopsOnRejectionCapOrProviderFailure(bool throws)
    {
        var critic = new Critic(AgentCriticDecision.Reject, throws);
        var result = await AgentTestHarness.Create(o =>
            { o.RequireConfirmationForMutations = false; o.Critic.Mode = AgentCriticMode.CriticOnMutating; o.Critic.FailOpen = false; o.Critic.MaxRejectionsPerStep = 1; })
            .WithNativeTool(Tool("write", "POST"), new Native()).WithCritic(critic)
            .WithScenario(s => s.ThenCallTool("write")).RunAsync("write");
        Assert.False(result.IsSuccess);
        Assert.StartsWith("CRITIC_", result.ErrorCode);
        Assert.Empty(result.ToolCallsExecuted);
        Assert.False(result.IsWaitingForApproval);
        Assert.NotEmpty(result.FinalResponse);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("{}")]
    [InlineData("{\"decision\":\"maybe\"}")]
    public void MalformedCriticVerdictIsAnError_NotImplicitApproval(string json)
        => Assert.Throws<InvalidOperationException>(() => AgentCriticBase.ParseVerdict(json));

    [Fact]
    public async Task RateLimitRetry_DoesNotConsumeThinkBudget_AndRetainsAttachmentsOnRetryAndLaterTurns()
    {
        var planner = new RetryPlanner();
        using var http = new HttpClient(new JsonResponse("{}"));
        var options = new AgentOptions { MaxThinkSteps = 2 };
        var registry = new AgentToolRegistry(options);
        var handler = new AgentThinkHandler(planner, registry, options, new PipelogiqApiClient(http, new() { ApiUrl = "http://test.invalid" }));
        var context = new StageContext
        {
            PipelineId = 1,
            StageId = 0,
            Payload = new()
            { [AgentConstants.Attachments] = new List<AgentAttachment> { new() { FileName = "evidence.png", Base64Data = "AA==", MediaType = "image/png" } } }
        };
        var retry = await handler.ExecuteAsync(context);
        Assert.Equal("RATE_LIMIT_EXCEEDED", retry.ErrorCode);
        Assert.False(context.Payload.ContainsKey(AgentConstants.ThinkStepCount));
        Assert.True((await handler.ExecuteAsync(context)).IsSuccess);
        Assert.True((await handler.ExecuteAsync(context)).IsSuccess);
        Assert.Equal(new[] { 1, 1, 1 }, planner.AttachmentCounts);
        Assert.Equal(2, context.Payload[AgentConstants.ThinkStepCount]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BudgetBlocksBothThinkAndPlan_EmitsOnce_AndHarnessReportsFailure(bool react)
    {
        var observer = new Observer();
        var planner = new RetryPlanner();
        var result = await AgentTestHarness.Create(o => { o.UseReActMode = react; o.TokenBudget.MaxInputTokensPerRun = 0; })
            .WithPlanner(planner).WithLifecycleObserver(observer).RunAsync("task", "same-session");
        Assert.False(result.IsSuccess);
        Assert.Equal("BUDGET_EXCEEDED", result.ErrorCode);
        Assert.Single(observer.Budgets);
        Assert.Empty(planner.AttachmentCounts);
        Assert.NotEmpty(result.FinalResponse);
    }

    [Fact]
    public async Task BudgetBlocksCriticAndSynthesis_WithoutResettingUsageOrCallingProviders()
    {
        var options = new AgentOptions { TokenBudget = new() { MaxInputTokensPerRun = 10 } };
        var context = new StageContext
        {
            PipelineId = 1,
            StageId = 0,
            Payload = new()
            { [AgentConstants.SessionTotalInputTokens] = 10L, [AgentConstants.PendingProposal] = new AgentThinkDecision { Action = AgentThinkAction.Done } }
        };
        var critic = new Critic(AgentCriticDecision.Approve);
        using var http = new HttpClient(new JsonResponse("{}"));
        var handler = new AgentCriticHandler(new Resolver(critic), new AgentToolRegistry(options), options,
            new PipelogiqApiClient(http, new() { ApiUrl = "http://test.invalid" }));
        Assert.Equal("BUDGET_EXCEEDED", (await handler.ExecuteAsync(context)).ErrorCode);
        Assert.Empty(critic.Proposals);
        var responder = new AgentResponderHandler(new RetryPlanner(), agentOptions: options);
        Assert.Equal("BUDGET_EXCEEDED", (await responder.ExecuteAsync(context)).ErrorCode);
        Assert.Equal(10L, context.Payload[AgentConstants.SessionTotalInputTokens]);
    }

    [Fact]
    public async Task HarnessCancellationIsPropagated_AndNotificationFailureIsNotReportedAsSuccess()
    {
        using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AgentTestHarness.Create().RunAsync("task", ct: cts.Token));
        var result = await AgentTestHarness.Create(o => o.RequireConfirmationForMutations = true).WithNativeTool(Tool("write", "POST"), new Native())
            .WithNotificationRouter(new FailedNotifications()).WithScenario(s => s.ThenCallTool("write")).RunAsync("write");
        Assert.False(result.IsSuccess);
        Assert.Equal("STAGE_FAILED", result.ErrorCode);
        Assert.Empty(result.ToolCallsExecuted);
    }

    private static AgentToolDefinition Tool(string name, string method) => new() { Name = name, Description = name, HttpMethod = method };
    private sealed class Native(Func<IReadOnlyDictionary<string, object?>, AgentToolOutput>? output = null) : IAgentToolHandler
    {
        public List<IReadOnlyDictionary<string, object?>> Parameters { get; } = [];
        public Task<AgentToolOutput> ExecuteAsync(IReadOnlyDictionary<string, object?> parameters, IStageContext? context = null, CancellationToken ct = default)
        { Parameters.Add(parameters); return Task.FromResult(output?.Invoke(parameters) ?? AgentToolOutput.Success("ok")); }
    }
    private sealed class Policy(Func<AgentToolExecutionContext, bool> allow) : IAgentToolPolicy
    {
        public List<AgentToolExecutionContext> Calls { get; } = [];
        public Task<bool> CanExecuteAsync(AgentToolExecutionContext context, CancellationToken ct = default)
        { Calls.Add(context); return Task.FromResult(allow(context)); }
    }
    private sealed class Critic(AgentCriticDecision decision, bool throws = false) : IAgentCritic
    {
        public List<AgentThinkDecision> Proposals { get; } = [];
        public Task<AgentCriticVerdict> ReviewAsync(string originalMessage, IReadOnlyList<AgentConversationTurn> history,
            AgentThinkDecision proposal, IReadOnlyList<AgentToolDefinition> tools, AgentCriticOptions criticOptions, CancellationToken ct = default)
        { Proposals.Add(proposal); if (throws) throw new HttpRequestException("fixture unavailable"); return Task.FromResult(new AgentCriticVerdict { Decision = decision, Feedback = "Review the amount." }); }
    }
    private sealed class Resolver(IAgentCritic critic) : IAgentCriticResolver { public IAgentCritic Resolve(AgentLlmProvider provider) => critic; }
    private sealed class Observer : IAgentLifecycleObserver
    {
        public List<AgentApprovalLifecycleEvent> Approvals { get; } = [];
        public List<AgentToolLifecycleEvent> Tools { get; } = [];
        public List<AgentBudgetLifecycleEvent> Budgets { get; } = [];
        public Task OnApprovalRequestedAsync(AgentApprovalLifecycleEvent e, CancellationToken ct = default) { Approvals.Add(e); return Task.CompletedTask; }
        public Task OnToolExecutedAsync(AgentToolLifecycleEvent e, CancellationToken ct = default) { Tools.Add(e); return Task.CompletedTask; }
        public Task OnBudgetWarningAsync(AgentBudgetLifecycleEvent e, CancellationToken ct = default) { Budgets.Add(e); return Task.CompletedTask; }
    }
    private sealed class RetryPlanner : ILlmPlanner
    {
        public List<int> AttachmentCounts { get; } = [];
        public Task<AgentThinkDecision> ThinkAsync(string originalMessage, IReadOnlyList<AgentConversationTurn> history, IReadOnlyList<AgentToolDefinition> tools,
            bool requireConfirmationForMutations, string? systemPrompt = null, IReadOnlyList<AgentAttachment>? attachments = null, CancellationToken ct = default)
        { AttachmentCounts.Add(attachments?.Count ?? 0); if (AttachmentCounts.Count == 1) throw new HttpRequestException("rate", null, HttpStatusCode.TooManyRequests); return Task.FromResult(new AgentThinkDecision { Action = AgentThinkAction.Done, FinalAnswer = "done" }); }
        public Task<AgentPlan> PlanAsync(string userMessage, IReadOnlyList<AgentToolDefinition> tools, string? systemPrompt = null, CancellationToken ct = default) => throw new InvalidOperationException("Unexpected model call");
        public Task<AgentTextResult> SynthesizeAsync(string originalMessage, IReadOnlyList<AgentToolResult> results, CancellationToken ct = default) => throw new InvalidOperationException("Unexpected model call");
    }
    private sealed class FailedNotifications : IAgentNotificationRouter
    { public Task<AgentNotificationDispatchResult> NotifyAsync(IStageContext? context, AgentNotification notification, CancellationToken ct = default) => Task.FromResult(new AgentNotificationDispatchResult { Delivered = false }); }
    private sealed class JsonResponse(string json) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) }); }
}