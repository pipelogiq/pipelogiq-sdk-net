using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using PipelogiqSDK.Contracts;

namespace PipelogiqSDK.Execution;

internal static class PayloadConverter
{
    private static readonly JsonSerializerOptions SerializeOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions DeserializeOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public static Dictionary<string, object> FromContextItems(IEnumerable<ContextItem> contextItems)
    {
        var payload = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        foreach (var contextItem in contextItems)
        {
            if (string.IsNullOrWhiteSpace(contextItem.Key) || contextItem.IsDeleted)
                continue;

            payload[contextItem.Key] = DeserializeContextItem(contextItem)!;
        }

        return payload;
    }

    public static List<ContextItem> ToContextItems(
        Dictionary<string, object>? payload,
        IEnumerable<ContextItem>? existingContextItems = null)
    {
        if (payload == null || payload.Count == 0)
            return new List<ContextItem>();

        var sensitiveKeys = existingContextItems?
            .Where(item => item.IsSensitive && !string.IsNullOrWhiteSpace(item.Key))
            .Select(item => item.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var contextItems = new List<ContextItem>(payload.Count);

        foreach (var (key, value) in payload)
        {
            var valueType = value?.GetType() ?? typeof(object);
            var valueTypeName = valueType.AssemblyQualifiedName ?? valueType.FullName ?? typeof(object).FullName!;

            contextItems.Add(new ContextItem
            {
                Key = key,
                Value = JsonSerializer.Serialize(value, valueType, SerializeOptions),
                ValueType = valueTypeName,
                IsSensitive = sensitiveKeys.Contains(key)
            });
        }

        return contextItems;
    }

    public static object? DeserializeJson(string json, Type targetType)
        => JsonSerializer.Deserialize(json, targetType, DeserializeOptions);

    // Snapshot serialized values before the handler runs so nested mutations are detected too.
    public static Dictionary<string, ContextItem> Snapshot(Dictionary<string, object>? payload,
        IEnumerable<ContextItem>? existing = null)
        => ToContextItems(payload, existing).ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);

    public static List<ContextItem> CreatePatch(Dictionary<string, ContextItem> initial,
        Contracts.StageContext context, IEnumerable<ContextItem>? explicitItems)
    {
        var sensitive = initial.Values.Where(item => item.IsSensitive).Select(item => item.Key)
            .Concat(context.SensitiveKeys).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var current = Snapshot(context.Payload);
        var patch = new Dictionary<string, ContextItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in current.Values)
        {
            item.IsSensitive = sensitive.Contains(item.Key);
            if (!initial.TryGetValue(item.Key, out var previous) ||
                previous.Value != item.Value || previous.IsSensitive != item.IsSensitive)
            {
                if (previous is not null) item.Key = previous.Key;
                patch[item.Key] = item;
            }
        }
        foreach (var previous in initial.Values)
            if (!current.ContainsKey(previous.Key))
                patch[previous.Key] = new ContextItem
                {
                    Key = previous.Key,
                    Value = "null",
                    ValueType = previous.ValueType,
                    IsSensitive = previous.IsSensitive,
                    IsDeleted = true
                };

        foreach (var item in explicitItems ?? Enumerable.Empty<ContextItem>())
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(item.Key);
            var key = initial.TryGetValue(item.Key, out var previous) ? previous.Key : item.Key;
            patch[key] = new ContextItem
            {
                Key = key,
                Value = item.Value,
                ValueType = item.ValueType,
                IsDeleted = item.IsDeleted,
                IsSensitive = item.IsSensitive || sensitive.Contains(key)
            };
        }
        return patch.Values.ToList();
    }

    private static object? DeserializeContextItem(ContextItem contextItem)
    {
        var type = ResolveType(contextItem.ValueType);

        if (type != null && TryDeserialize(contextItem.Value, type, out var typedValue))
            return typedValue;

        if (TryDeserialize(contextItem.Value, typeof(object), out var genericValue))
            return genericValue;

        // Backward-compatible fallback for legacy payloads that were not JSON-serialized.
        return contextItem.Value;
    }

    private static Type? ResolveType(string? valueType)
    {
        if (string.IsNullOrWhiteSpace(valueType))
            return null;

        return Type.GetType(valueType);
    }

    private static bool TryDeserialize(string? json, Type targetType, out object? value)
    {
        try
        {
            value = JsonSerializer.Deserialize(json ?? "null", targetType, DeserializeOptions);
            return true;
        }
        catch
        {
            value = null;
            return false;
        }
    }
}