using System.Reflection;

using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;

namespace PipelogiqSDK.Execution;

internal static class WorkerRuntime
{
    internal static void ValidateHandler(string name, Type type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(type);
        if (type.IsAbstract || type.ContainsGenericParameters)
            throw new ArgumentException("Handler type must be a concrete, closed type.", nameof(type));
        if (!typeof(IStageHandler).IsAssignableFrom(type) && !type.GetInterfaces().Any(i =>
                i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IStageHandler<>)))
            throw new ArgumentException("Handler must implement IStageHandler or IStageHandler<T>.", nameof(type));
    }

    internal static WorkerBootstrapRequest Bootstrap(PipelogiqRunnerOptions options, IEnumerable<string> handlers)
    {
        var capabilities = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        { ["batchAck"] = false, ["otel"] = false };
        foreach (var item in options.Capabilities ?? new()) capabilities[item.Key] = item.Value;
        var metadata = new Dictionary<string, string>(options.Metadata ?? new(), StringComparer.OrdinalIgnoreCase)
        { ["sdk"] = "dotnet" };
        return new WorkerBootstrapRequest
        {
            WorkerName = First(options.WorkerName, Environment.GetEnvironmentVariable("PIPELOGIQ_WORKER_NAME"), "pipelogiq-dotnet-worker"),
            InstanceId = First(options.InstanceId, Environment.GetEnvironmentVariable("PIPELOGIQ_INSTANCE_ID"), $"{Environment.MachineName}-{Environment.ProcessId}"),
            WorkerVersion = First(options.WorkerVersion, Assembly.GetEntryAssembly()?.GetName().Version?.ToString(), "unknown"),
            SdkVersion = typeof(WorkerRuntime).Assembly.GetName().Version?.ToString() ?? "unknown",
            Environment = First(options.Environment, Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"), "prod"),
            HostName = Environment.MachineName,
            Pid = Environment.ProcessId,
            SupportedHandlers = handlers.ToList(),
            Capabilities = capabilities,
            Metadata = metadata
        };
    }

    // WaitAsync bounds worker lifecycle without disposing a handler's scope while its code still runs.
    // The abandoned execution owns its scope until completion and cannot publish a late result.
    internal static async Task<IStageResult> ExecuteAsync(StageExecutor executor, StageExecutionData data)
    {
        var task = Task.Run(() => executor.ExecuteStageHandlerAsync(data), CancellationToken.None);
        Observe(task);
        return await task.WaitAsync(data.CancellationToken);
    }

    internal static void Observe(Task task)
        => _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private static string First(params string?[] values) => values.First(v => !string.IsNullOrWhiteSpace(v))!;
}