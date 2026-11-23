using System.Diagnostics;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.Execution;
using PipelogiqSDK.StageHelper;

using Xunit;

namespace Pipelogiq.Sdk.Runtime.Tests;

public sealed class ExecutionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void InvalidConcurrency_IsRejected(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PipelogiqSDK.Configuration.PipelogiqRunnerOptions { MaxConcurrency = value });
    }

    [Fact]
    public async Task ConcurrentHandlerTypes_HaveIndependentScopesUntilEachExecutionCompletes()
    {
        var instances = new System.Collections.Concurrent.ConcurrentBag<Dependency>();
        var completions = new SemaphoreSlim(0);
        var services = new ServiceCollection()
            .AddScoped(_ => { var d = new Dependency(); instances.Add(d); return d; })
            .AddTransient(provider => new AsyncScopedHandler(provider.GetRequiredService<Dependency>(), completions));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var executor = new StageExecutor(provider);
        var tasks = Enumerable.Range(0, 4).Select(_ => executor.ExecuteStageHandlerAsync(new() { HandlerType = typeof(AsyncScopedHandler) })).ToArray();
        try
        {
            Assert.Equal(4, instances.Count);
            Assert.All(instances, dependency => Assert.False(dependency.Disposed));
            completions.Release();
            await Task.WhenAny(tasks).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Single(instances, dependency => dependency.Disposed);
        }
        finally { completions.Release(4); await Task.WhenAll(tasks); completions.Dispose(); }
        Assert.All(instances, dependency => Assert.True(dependency.Disposed));
    }

    [Fact]
    public async Task AddItem_WritesCurrentContext_WithoutPipelineId_AndDoesNotLeakToAnotherExecution()
    {
        var first = await Execute(new Handler(ctx => { ctx.AddItem("order", 42); return StageResult.Success("ok"); }));
        Assert.Equal("42", Assert.Single(first.ContextItems!, x => x.Key == "order").Value);
        var second = await Execute(new Handler(_ => StageResult.Success("ok")));
        Assert.DoesNotContain(second.ContextItems!, x => x.Key == "order");
    }

    [Fact]
    public async Task ParallelBranches_SendOnlyTheirChanges_AndDetectNestedMutations()
    {
        var initial = new List<ContextItem> { Item("a", 0), Item("b", 0), Item("nested", new Dictionary<string, int> { { "n", 0 } }) };
        var results = await Task.WhenAll(
            Execute(new Handler(ctx => { ctx!.Payload!["a"] = 1; return StageResult.Success("a"); }), initial),
            Execute(new Handler(ctx => { ctx!.Payload!["b"] = 1; return StageResult.Success("b"); }), initial),
            Execute(new Handler(ctx => { ((Dictionary<string, int>)ctx!.Payload!["nested"])["n"] = 1; return StageResult.Success("n"); }), initial));
        Assert.DoesNotContain(results[0].ContextItems!, x => x.Key == "b");
        Assert.DoesNotContain(results[1].ContextItems!, x => x.Key == "a");
        var merged = initial.ToDictionary(x => x.Key, x => x.Value);
        foreach (var patch in results.SelectMany(x => x.ContextItems!)) merged[patch.Key] = patch.Value;
        Assert.Equal("1", merged["a"]); Assert.Equal("1", merged["b"]);
        Assert.Equal(1, JsonDocument.Parse(merged["nested"]).RootElement.GetProperty("n").GetInt32());
    }

    [Fact]
    public async Task Deletion_IsExplicit_WhileMissingUnchangedKeysAreNotDeletions()
    {
        var result = await Execute(new Handler(ctx => { ctx!.Payload!.Remove("remove"); return StageResult.Success("ok"); }), [Item("remove", 1), Item("keep", 2)]);
        Assert.True(Assert.Single(result.ContextItems!, x => x.Key == "remove").IsDeleted);
        Assert.DoesNotContain(result.ContextItems!, x => x.Key == "keep");
    }

    [Fact]
    public async Task ExplicitResultsAndLogs_AreMerged_AndSensitivityCannotBeDowngraded()
    {
        var secret = Item("existing", "old"); secret.IsSensitive = true;
        var logger = new PipelineLogger();
        var result = await Execute(new Handler(ctx =>
        {
            ctx!.AddSensitiveItem("newSecret", "new"); ctx.AddItem("existing", "updated"); ctx.LogInfo("context log");
            var r = StageResult.Success("ok"); r.ContextItems = [Item("explicit", 5), Item("existing", "explicit updated")];
            r.Logs = [new StageLogDto { Message = "explicit log", LogLevel = "Information" }]; return r;
        }), [secret], logger);
        Assert.True(Assert.Single(result.ContextItems!, x => x.Key == "existing").IsSensitive);
        Assert.True(Assert.Single(result.ContextItems!, x => x.Key == "newSecret").IsSensitive);
        Assert.Equal("5", Assert.Single(result.ContextItems!, x => x.Key == "explicit").Value);
        Assert.Equal(new[] { "context log", "explicit log" }, result.Logs!.Select(x => x.Message));
        Assert.Equal(2, logger.Logs.Count);
    }

    [Fact]
    public async Task ExplicitSensitiveFlag_PreservesNewSecretAndDeletion()
    {
        var result = await Execute(new Handler(ctx =>
        {
            ctx.AddItem("newSecret", "value"); var r = StageResult.Success("ok");
            var item = Item("newSecret", "value"); item.IsSensitive = true;
            r.ContextItems = [item, new() { Key = "removed", Value = "null", ValueType = "System.Object", IsDeleted = true }]; return r;
        }));
        Assert.True(Assert.Single(result.ContextItems!, x => x.Key == "newSecret").IsSensitive);
        Assert.True(Assert.Single(result.ContextItems!, x => x.Key == "removed").IsDeleted);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("{\"amount\":\"not a number\"}")]
    public async Task InvalidInput_NeverCallsHandler(string input)
    {
        var handler = new TypedHandler();
        var result = await Executor().ExecuteStageHandlerAsync(new() { HandlerInstance = handler, JsonInput = input });
        Assert.Equal(0, handler.Calls); Assert.False(result.IsSuccess); Assert.Equal(StageErrorCodes.ValidationError, result.ErrorCode);
        Assert.False(((IClassifiedStageResult)result).Retryable);
    }

    [Fact]
    public async Task ValidInput_AcceptsCamelCaseAndNumericStrings()
    {
        var handler = new TypedHandler();
        var result = await Executor().ExecuteStageHandlerAsync(new() { HandlerInstance = handler, JsonInput = "{\"amount\":\"12\"}" });
        Assert.True(result.IsSuccess); Assert.Equal(12, handler.Amount);
    }

    [Fact]
    public async Task HandlerType_GetsFreshScope_AndAsyncDisposableDependenciesAreReleased()
    {
        var instances = new List<Dependency>();
        var services = new ServiceCollection().AddScoped(_ => { var d = new Dependency(); instances.Add(d); return d; }).AddTransient<ScopedHandler>();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var executor = new StageExecutor(provider);
        for (var i = 0; i < 3; i++) await executor.ExecuteStageHandlerAsync(new() { HandlerType = typeof(ScopedHandler) });
        Assert.Equal(3, instances.Count); Assert.All(instances, d => Assert.True(d.Disposed));
    }

    [Fact]
    public async Task FailureResult_MarksStageSpanAsError()
    {
        Activity? span = null;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "PipelogiqSDK",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => { if (a.GetTagItem("pipelogiq.pipeline.id") is int id && id == 19482) span = a; }
        };
        ActivitySource.AddActivityListener(listener);
        await Executor().ExecuteStageHandlerAsync(new() { PipelineId = 19482, HandlerInstance = new Handler(_ => StageResult.BusinessRejected("no")) });
        Assert.NotNull(span); Assert.Equal(ActivityStatusCode.Error, span!.Status);
        Assert.Equal(StageErrorCodes.BusinessRejected, span.GetTagItem("pipelogiq.error.code"));
    }

    [Fact]
    public async Task ConcurrentContextHelpers_PreserveEveryEntry()
    {
        var result = await Execute(new Handler(ctx =>
        {
            Parallel.For(0, 2000, i => ctx.AddItem("key-" + i, i));
            return StageResult.Success("ok");
        }));
        Assert.Equal(2000, result.ContextItems!.Count(item => item.Key.StartsWith("key-", StringComparison.Ordinal)));
    }

    [Fact]
    public void ConcurrentLogs_AreCompleteAndSnapshotMutationDoesNotAffectCollector()
    {
        var logger = new PipelineLogger();
        Parallel.For(0, 16, _ => { for (var j = 0; j < 10000; j++) logger.Info("entry"); });
        Assert.Equal(160000, logger.Logs.Count); Assert.All(logger.Logs, x => Assert.NotNull(x));
        logger.Logs.Clear(); Assert.Equal(160000, logger.Logs.Count);
    }

    private static StageExecutor Executor() => new(new ServiceCollection().BuildServiceProvider());
    private static Task<IStageResult> Execute(IStageHandler h, List<ContextItem>? initial = null, PipelineLogger? logger = null)
        => Executor().ExecuteStageHandlerAsync(new() { HandlerInstance = h, ContextItems = initial, Logger = logger });
    internal static ContextItem Item<T>(string key, T value) => new() { Key = key, Value = JsonSerializer.Serialize(value), ValueType = typeof(T).AssemblyQualifiedName! };
    private sealed class Handler(Func<IStageContext?, IStageResult> fn) : IStageHandler
    { public Task<IStageResult> ExecuteAsync(IStageContext? ctx = null) => Task.FromResult(fn(ctx)); }
    private sealed class Input { public int Amount { get; set; } }
    private sealed class TypedHandler : IStageHandler<Input>
    { public int Calls; public int Amount; public Task<IStageResult> ExecuteAsync(Input input, IStageContext? ctx = null) { Calls++; Amount = input.Amount; return Task.FromResult<IStageResult>(StageResult.Success("ok")); } }
    private sealed class Dependency : IAsyncDisposable { public bool Disposed; public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; } }
    private sealed class ScopedHandler(Dependency dependency) : IStageHandler
    { public Task<IStageResult> ExecuteAsync(IStageContext? ctx = null) { Assert.False(dependency.Disposed); return Task.FromResult<IStageResult>(StageResult.Success("ok")); } }
    private sealed class AsyncScopedHandler(Dependency dependency, SemaphoreSlim completions) : IStageHandler
    {
        public async Task<IStageResult> ExecuteAsync(IStageContext? ctx = null)
        {
            Assert.False(dependency.Disposed);
            await completions.WaitAsync();
            Assert.False(dependency.Disposed);
            return StageResult.Success("ok");
        }
    }
}
