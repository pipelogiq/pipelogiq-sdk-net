using System.Diagnostics;
using System.Text.Json;

using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.Execution;

namespace PipelogiqSDK.Builders;

/// <summary>
/// Base class for SDK builders with shared API key, keywords, and context handling.
/// </summary>
/// <typeparam name="TSelf">Concrete builder type.</typeparam>
public abstract class BaseBuilder<TSelf> : MetadataBuilder<TSelf> where TSelf : BaseBuilder<TSelf>
{
    private const string TraceparentKey = "traceparent";
    private const string TracestateKey = "tracestate";
    private const string OutboundActivityName = "pipelogiq.pipeline.send";
    private static readonly ActivitySource OutboundActivitySource = new("PipelogiqSDK");

    /// <summary>Context values accumulated for pipeline creation.</summary>
    protected readonly List<ContextItem> ContextItems = new();

    /// <summary>Initializes pipeline metadata and transport from explicit options or the deprecated single-application fallback.</summary>
    protected BaseBuilder(PipelogiqRunnerOptions? options = null) : base(options) { }

    /// <summary>
    /// Adds a context item to outbound payload.
    /// </summary>
    /// <param name="key">Context key.</param>
    /// <param name="value">Context value.</param>
    /// <returns>Current builder instance.</returns>
    public virtual TSelf AddContextItem(string key, object value)
    {
        return AddContextItemCore(key, value, isSensitive: false);
    }

    /// <summary>
    /// Adds a context item that must be redacted from logs and status responses.
    /// Do not use pipeline context as the system of record for business secrets.
    /// </summary>
    /// <param name="key">Context key.</param>
    /// <param name="value">Context value.</param>
    /// <returns>Current builder instance.</returns>
    public virtual TSelf AddSensitiveContextItem(string key, object value)
    {
        return AddContextItemCore(key, value, isSensitive: true);
    }

    /// <summary>
    /// Builds context items and injects current trace context when available.
    /// </summary>
    /// <returns>Context items list for outbound payload.</returns>
    protected List<ContextItem> BuildContextItemsWithCurrentActivityTraceContext()
    {
        var contextItems = ContextItems
            .Select(item => new ContextItem
            {
                Key = item.Key,
                Value = item.Value,
                ValueType = item.ValueType,
                IsSensitive = item.IsSensitive,
            })
            .ToList();

        var hasTraceparent = HasContextItem(contextItems, TraceparentKey);
        var hasTracestate = HasContextItem(contextItems, TracestateKey);

        using var createdActivity = EnsureCurrentActivityForTraceContext(hasTraceparent);
        var activity = Activity.Current;
        if (activity == null)
            return contextItems;

        if (!hasTraceparent && !string.IsNullOrWhiteSpace(activity.Id))
            contextItems.Add(CreateContextItem(TraceparentKey, activity.Id!));

        if (!hasTracestate && !string.IsNullOrWhiteSpace(activity.TraceStateString))
            contextItems.Add(CreateContextItem(TracestateKey, activity.TraceStateString!));

        return contextItems;
    }

    private static Activity? EnsureCurrentActivityForTraceContext(bool hasTraceparent)
    {
        if (Activity.Current != null || hasTraceparent)
            return null;

        var activity = OutboundActivitySource.StartActivity(OutboundActivityName, ActivityKind.Producer);
        if (activity != null)
            return activity;

        // Keep propagation deterministic even without external listeners.
        var fallbackActivity = new Activity(OutboundActivityName);
        fallbackActivity.SetIdFormat(ActivityIdFormat.W3C);
        fallbackActivity.Start();
        return fallbackActivity;
    }

    private static bool HasContextItem(IEnumerable<ContextItem> items, string key)
    {
        return items.Any(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    private static ContextItem CreateContextItem(string key, object value)
    {
        var valueType = value.GetType();

        return new ContextItem
        {
            Key = key,
            Value = JsonSerializer.Serialize(value),
            ValueType = valueType.AssemblyQualifiedName ?? valueType.FullName ?? string.Empty,
            IsSensitive = false,
        };
    }

    private TSelf AddContextItemCore(string key, object value, bool isSensitive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        ContextItems.Add(new ContextItem
        {
            Key = key,
            Value = JsonSerializer.Serialize(value),
            ValueType = value.GetType().AssemblyQualifiedName ?? value.GetType().FullName ?? string.Empty,
            IsSensitive = isSensitive,
        });
        return (TSelf)this;
    }

}