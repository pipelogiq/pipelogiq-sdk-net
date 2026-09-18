using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Contracts;

namespace PipelogiqSDK.StageHelper;

/// <summary>Helpers for mutating the current execution context.</summary>
public static class PipelineContextBuilder
{
    /// <summary>Adds or replaces a value in the current execution context.</summary>
    public static void AddItem(this IStageContext? context, string key, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (context is null) return;
        lock (Sync(context))
        {
            context.Payload ??= new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            context.Payload[key] = value!;
        }
    }

    /// <summary>Adds a value that must remain redacted in logs and public responses.</summary>
    public static void AddSensitiveItem(this IStageContext context, string key, object? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context is not StageContext executionContext)
            throw new ArgumentException("Sensitive values require a StageContext.", nameof(context));
        lock (executionContext.MutationSync)
        {
            context.AddItem(key, value);
            executionContext.SensitiveKeys.Add(key);
        }
    }

    /// <summary>Removes a context value; execution emits an explicit deletion patch.</summary>
    public static bool RemoveItem(this IStageContext? context, string key)
    {
        if (context is null) return false;
        lock (Sync(context)) return context.Payload?.Remove(key) ?? false;
    }

    private static object Sync(IStageContext context)
        => context is StageContext execution ? execution.MutationSync : context;
}