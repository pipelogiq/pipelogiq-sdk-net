using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Api;
using PipelogiqSDK.Builders;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.Http.Api;
using PipelogiqSDK.Http.Runner;
using PipelogiqSDK.Runner;
using PipelogiqSDK.StageHelper;

using Xunit;

namespace Pipelogiq.Sdk.Integration.Tests;

public sealed class ServerTheoryAttribute : TheoryAttribute
{
    public ServerTheoryAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PIPELOGIQ_TEST_API_URL")) ||
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PIPELOGIQ_TEST_API_KEY")))
            Skip = "Requires an isolated running Pipelogiq API, scheduler and RabbitMQ (PIPELOGIQ_TEST_API_URL and PIPELOGIQ_TEST_API_KEY).";
    }
}

[Trait("Category", "Integration")]
public sealed class ServerRoundTripTests
{
    [ServerTheory]
    [InlineData("http")]
    [InlineData("amqp")]
    public async Task WorkerCompletesContextRetryAppendAndIdempotencyRoundTrips(string transport)
    {
        var options = Options(transport);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        using var stop = new CancellationTokenSource();
        var services = new ServiceCollection().AddLogging();
        if (transport == "http") services.AddPipelogiqHttpWorker(options); else services.AddPipelogiq(options);
        services.AddSingleton<Observations>();
        services.AddScoped<ScopeProbe>();
        services.AddTransient<RoundTripHandler>();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var name = $"sdk-test-{transport}-{Guid.NewGuid():N}";
        Task running;
        if (transport == "http")
        {
            var runner = provider.GetRequiredService<HttpPipelineRunner>();
            runner.RegisterHandler(name, typeof(RoundTripHandler));
            running = runner.StartAsync(stop.Token);
        }
        else
        {
            var runner = provider.GetRequiredService<PipelineRunner>();
            runner.RegisterHandler(name, typeof(RoundTripHandler));
            running = runner.StartAsync(stop.Token);
        }
        try
        {
            var builder = PipelineBuilder.Create(name, options)
                .WithIdempotencyKey(name)
                .AddLabel("suite", "hardening")
                .AddContextItem("removeMe", "delete this")
                .AddContextItem("stable", "unchanged")
                .AddSensitiveContextItem("secret", "private-original-value")
                .WithAction("first", name, new Input("first", name))
                .WithAction("retry", name, new Input("retry", name), new StageOptions { MaxRetries = 1, RetryInterval = 1, Backoff = "fixed" })
                .WithAction("verify", name, new Input("verify", name));
            var created = await builder.SendAsync(deadline.Token);
            var duplicate = await builder.SendAsync(deadline.Token);
            Assert.Equal(created.Id, duplicate.Id);
            Assert.True(duplicate.WasExisting);
            var client = provider.GetRequiredService<PipelogiqApiClient>();
            var completed = await WaitForTerminal(client, created.Id, running, deadline.Token);
            Assert.Equal("Completed", completed.Status);
            Assert.Equal(4, completed.Stages!.Count);
            Assert.All(completed.Stages, s => Assert.Equal("Completed", s.Status));
            var observations = provider.GetRequiredService<Observations>();
            Assert.Equal(new[] { "first", "retry", "retry", "verify", "appended" }, observations.Steps.ToArray());
            Assert.Equal(5, observations.ScopeIds.Distinct().Count());
            Assert.Equal(5, observations.Disposed);
            Assert.DoesNotContain(completed.PipelineContextItems!, c => c.Key == "removeMe" || c.Key == "secret");
            Assert.Contains(completed.PipelineContextItems!, c => c.Key == "forwarded" && c.Value.Contains("persisted"));
            var visible = JsonSerializer.Serialize(completed);
            Assert.DoesNotContain("private-original-value", visible);
            Assert.DoesNotContain("private-new-value", visible);
            Assert.Contains("[REDACTED]", visible);

            // A public redacted definition must still execute using its original internal secrets.
            var scheduleName = name + "-schedule";
            using var schedule = ScheduleBuilder.Create(scheduleName, options).Every(TimeSpan.FromHours(12))
                .AddContextItem("stable", "unchanged").AddContextItem("removeMe", "temporary")
                .AddSensitiveContextItem("secret", "private-original-value")
                .WithAction("first", name, new Input("first", name))
                .WithAction("verify", name, new Input("verify", name));
            await schedule.ApplyAsync(deadline.Token);
            try
            {
                var fired = await client.TriggerScheduleAsync(scheduleName, ct: deadline.Token);
                var scheduledRun = await WaitForTerminal(client, fired.PipelineId, running, deadline.Token);
                Assert.Equal("Completed", scheduledRun.Status);
                Assert.Equal(3, scheduledRun.Stages!.Count);
                Assert.DoesNotContain("private-original-value", JsonSerializer.Serialize(scheduledRun));
            }
            finally { await client.ArchiveScheduleAsync(scheduleName, CancellationToken.None); }
        }
        finally
        {
            stop.Cancel();
            try { await running.WaitAsync(TimeSpan.FromSeconds(12)); } catch (OperationCanceledException) { }
        }
    }

    [ServerTheory]
    [InlineData("stable-schedule")]
    public async Task ScheduleReapplyDoesNotChangeVersionOrLeakSecrets(string unused)
    {
        var options = Options(unused);
        var name = $"sdk-test-schedule-{Guid.NewGuid():N}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var client = new PipelogiqApiClient(options);
        try
        {
            ScheduleBuilder Build() => ScheduleBuilder.Create(name, options).Every(TimeSpan.FromHours(12))
                .AddSensitiveContextItem("token", "private-schedule-value")
                .WithAction("later", "unregistered-test-handler", new { Value = 42 });
            ScheduleResponse first;
            using (new Activity("first deploy").Start()) first = await Build().ApplyAsync(timeout.Token);
            ScheduleResponse second;
            using (new Activity("second deploy").Start()) second = await Build().ApplyAsync(timeout.Token);
            Assert.Equal(first.DefinitionVersion, second.DefinitionVersion);
            var read = await client.GetScheduleAsync(name, timeout.Token);
            var visible = JsonSerializer.Serialize(read);
            Assert.DoesNotContain(options.ApiKey!, visible);
            Assert.DoesNotContain("private-schedule-value", visible);
            Assert.Contains("[REDACTED]", visible);
            await client.PauseScheduleAsync(name, timeout.Token);
            await client.ResumeScheduleAsync(name, timeout.Token);
        }
        finally { await client.ArchiveScheduleAsync(name, CancellationToken.None); }
    }

    private static PipelogiqRunnerOptions Options(string name) => new()
    {
        ApiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_TEST_API_URL")!,
        ApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_TEST_API_KEY")!,
        WorkerName = "hardening-" + name,
        InstanceId = Guid.NewGuid().ToString("N"),
        DrainGracePeriod = TimeSpan.FromSeconds(5),
        ApiTimeout = TimeSpan.FromSeconds(10)
    };

    private static async Task<PipelineResponse> WaitForTerminal(PipelogiqApiClient client, int id, Task runner, CancellationToken ct)
    {
        while (true)
        {
            if (runner.IsCompleted) await runner;
            var pipeline = await client.GetPipelineAsync(id, ct);
            if (pipeline.IsTerminal == true || pipeline.Status is "Completed" or "Failed" or "Cancelled") return pipeline;
            await Task.Delay(100, ct);
        }
    }

    public sealed record Input(string Step, string Handler);
    public sealed class Observations
    {
        public ConcurrentQueue<string> Steps { get; } = new();
        public ConcurrentQueue<Guid> ScopeIds { get; } = new();
        public int Disposed;
    }
    public sealed class ScopeProbe(Observations observations) : IDisposable
    {
        public Guid Id { get; } = Guid.NewGuid();
        public void Dispose() => Interlocked.Increment(ref observations.Disposed);
    }
    public sealed class RoundTripHandler(Observations observations, ScopeProbe scope) : IStageHandler<Input>
    {
        public Task<IStageResult> ExecuteAsync(Input input, IStageContext? context = null)
        {
            Assert.NotNull(context);
            observations.Steps.Enqueue(input.Step);
            observations.ScopeIds.Enqueue(scope.Id);
            Assert.False(string.IsNullOrEmpty(context.GetExecutionId()));
            Assert.Equal("unchanged", context.TryGetValue<string>("stable"));
            if (input.Step == "first")
            {
                context.AddItem("forwarded", "persisted");
                context.Payload!.Remove("removeMe");
                context.AddItem("secret", "private-new-value");
                context.LogInfo("private-original-value private-new-value");
                return Task.FromResult<IStageResult>(StageResult.Success("private-original-value private-new-value"));
            }
            Assert.Equal("persisted", context.TryGetValue<string>("forwarded"));
            Assert.False(context.Payload!.ContainsKey("removeMe"));
            if (input.Step == "retry" && context.GetAttempt() == 1)
                return Task.FromResult<IStageResult>(StageResult.UpstreamError("transient"));
            if (input.Step == "verify")
            {
                Assert.Equal("private-new-value", context.TryGetValue<string>("secret"));
                context.Payload.Remove("secret");
                return Task.FromResult<IStageResult>(StageResult.Success("verified", new[] { new StageInfo { StageName = "appended", StageHandlerName = input.Handler, Input = JsonSerializer.Serialize(new Input("appended", input.Handler)) } }));
            }
            if (input.Step == "appended") Assert.False(context.Payload.ContainsKey("secret"));
            return Task.FromResult<IStageResult>(StageResult.Success("ok"));
        }
    }
}