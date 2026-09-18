using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using PipelogiqSDK.Agent.Models;

namespace PipelogiqSDK.Agent.OpenApi;

/// <summary>
/// Parses an OpenAPI 3.x or Swagger 2.x specification and converts
/// each endpoint operation into an <see cref="AgentToolDefinition"/>.
/// </summary>
public static class OpenApiToolLoader
{
    private static readonly JsonSerializerOptions SerializeOptions = new() { WriteIndented = true };

    /// <summary>
    /// Loads tool definitions from an OpenAPI spec URL or file path.
    /// </summary>
    /// <param name="specUrlOrPath">HTTPS URL, HTTP URL, or local file path to the spec JSON.</param>
    /// <param name="options">Filtering and behavior options.</param>
    /// <param name="httpClient">Optional pre-configured HttpClient. A new one is created if null.</param>
    /// <param name="ct">Cancellation token.</param>
    public static async Task<List<AgentToolDefinition>> LoadAsync(
        string specUrlOrPath,
        OpenApiLoadOptions? options = null,
        HttpClient? httpClient = null,
        CancellationToken ct = default)
    {
        options ??= new OpenApiLoadOptions();

        var json = await FetchSpecAsync(specUrlOrPath, options, httpClient, ct);
        using var doc = JsonDocument.Parse(json);

        return ParseSpec(doc, options);
    }

    // ── Fetching ─────────────────────────────────────────────────────────────

    private static async Task<string> FetchSpecAsync(
        string specUrlOrPath,
        OpenApiLoadOptions options,
        HttpClient? httpClient,
        CancellationToken ct)
    {
        if (specUrlOrPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            specUrlOrPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            using var ownClient = httpClient == null ? new HttpClient() : null;
            var client = httpClient ?? ownClient!;

            using var request = new HttpRequestMessage(HttpMethod.Get, specUrlOrPath);
            if (options.SpecFetchHeaders != null)
                foreach (var (k, v) in options.SpecFetchHeaders)
                    request.Headers.TryAddWithoutValidation(k, v);
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(ct);
        }

        // Local file
        var path = specUrlOrPath.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
            ? specUrlOrPath[7..]
            : specUrlOrPath;

        return await File.ReadAllTextAsync(path, ct);
    }

    // ── Top-level parsing ─────────────────────────────────────────────────────

    private static List<AgentToolDefinition> ParseSpec(JsonDocument doc, OpenApiLoadOptions options)
    {
        var root = doc.RootElement;
        var tools = new List<AgentToolDefinition>();

        if (!root.TryGetProperty("paths", out var pathsEl))
            return tools;

        foreach (var pathProp in pathsEl.EnumerateObject())
        {
            var urlPath = pathProp.Name;

            // Apply path prefix exclusion
            if (options.ExcludePathPrefixes != null &&
                options.ExcludePathPrefixes.Any(prefix =>
                    urlPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                continue;

            foreach (var methodProp in pathProp.Value.EnumerateObject())
            {
                var method = methodProp.Name.ToUpperInvariant();
                if (!IsHttpMethod(method)) continue;

                var tool = ParseOperation(urlPath, method, pathProp.Value, methodProp.Value, root, options);
                if (tool != null)
                    tools.Add(tool);
            }
        }

        return tools;
    }

    private static AgentToolDefinition? ParseOperation(
        string urlPath,
        string method,
        JsonElement pathItem,
        JsonElement operationEl,
        JsonElement root,
        OpenApiLoadOptions options)
    {
        // operationId → tool name
        var operationId = operationEl.TryGetProperty("operationId", out var opIdEl)
            ? opIdEl.GetString()
            : GenerateOperationId(method, urlPath);

        if (string.IsNullOrWhiteSpace(operationId))
            return null;

        // Filtering
        if (options.IncludeOperations?.Count > 0 &&
            !options.IncludeOperations.Contains(operationId, StringComparer.OrdinalIgnoreCase))
            return null;

        if (options.ExcludeOperations?.Contains(operationId, StringComparer.OrdinalIgnoreCase) == true)
            return null;

        if (options.IncludeTags?.Count > 0)
        {
            var tags = GetTags(operationEl);
            if (!tags.Any(t => options.IncludeTags.Contains(t, StringComparer.OrdinalIgnoreCase)))
                return null;
        }

        // Description: summary → description → operationId
        var description = GetString(operationEl, "summary")
                          ?? GetString(operationEl, "description")
                          ?? operationId;

        var tool = new AgentToolDefinition
        {
            Name = operationId,
            Description = description,
            HttpMethod = method,
            TargetApiName = options.TargetApiName,
            UrlTemplate = urlPath,
            IsMutating = options.MutatingMethods.Contains(method),
            Params = new Dictionary<string, AgentToolParam>(),
        };

        // Operation-level parameters override inherited path-level definitions.
        if (pathItem.TryGetProperty("parameters", out var inheritedParams))
            ParseParameters(inheritedParams, root, tool.Params, options);
        if (operationEl.TryGetProperty("parameters", out var paramsEl))
            ParseParameters(paramsEl, root, tool.Params, options);

        // Parse request body (OpenAPI 3.x)
        if (operationEl.TryGetProperty("requestBody", out var bodyEl))
            ParseRequestBody(bodyEl, root, tool.Params, options);

        // Generate response example from first 2xx response
        tool.ResponseExample = ExtractResponseExample(operationEl, root, options);

        // Generate body example from body params
        tool.BodyExample = BuildBodyExample(tool.Params);

        return tool;
    }

    // ── Parameters ───────────────────────────────────────────────────────────

    private static void ParseParameters(
        JsonElement paramsEl,
        JsonElement root,
        Dictionary<string, AgentToolParam> target, OpenApiLoadOptions options)
    {
        foreach (var paramEl in paramsEl.EnumerateArray())
        {
            var resolved = ResolveRef(paramEl, root);
            if (resolved == null) continue;

            var name = GetString(resolved.Value, "name");
            if (string.IsNullOrWhiteSpace(name)) continue;

            var inValue = GetString(resolved.Value, "in") ?? "query";
            if (inValue == "header" || inValue == "cookie") continue; // skip non-relevant params

            var schema = resolved.Value.TryGetProperty("schema", out var sEl) ? (JsonElement?)sEl : null;
            var resolvedSchema = schema.HasValue ? ResolveRef(schema.Value, root) : null;

            var parameterSchema = resolvedSchema ?? resolved.Value; // Swagger 2 primitives are inline.
            if (inValue == "body")
            {
                if (resolvedSchema == null) throw new NotSupportedException("Swagger body parameter requires a schema.");
                EnsureObjectBody(resolvedSchema.Value);
                ExtractObjectProperties(resolvedSchema.Value, root, target, GetRequiredNames(resolvedSchema.Value), 64);
                continue;
            }
            var param = BuildParameter(parameterSchema, root, 64);
            param.In = inValue;
            param.Description = GetString(resolved.Value, "description") ?? param.Description ?? name;
            param.Required = GetBool(resolved.Value, "required") ?? (inValue == "path");
            param.Example ??= ExtractExample(resolved.Value);
            if (target.TryGetValue(name!, out var previous) && previous.In != inValue)
                throw new NotSupportedException($"Parameters named '{name}' in multiple locations require a custom tool definition.");
            target[name!] = param;
        }
    }

    private static void ParseRequestBody(
        JsonElement bodyEl,
        JsonElement root,
        Dictionary<string, AgentToolParam> target,
        OpenApiLoadOptions options)
    {
        var resolved = ResolveRef(bodyEl, root);
        if (resolved == null) return;

        var schema = ExtractJsonSchema(resolved.Value, root);
        if (schema == null) throw new NotSupportedException("Request bodies require an application/json (or +json) schema. Use a custom tool for multipart/form bodies.");

        var schemaEl = schema.Value;
        var schemaResolved = ResolveRef(schemaEl, root);
        if (schemaResolved == null) return;

        EnsureObjectBody(schemaResolved.Value);
        var requiredNames = GetRequiredNames(schemaResolved.Value);
        ExtractObjectProperties(schemaResolved.Value, root, target, requiredNames, 64);
    }

    private static void EnsureObjectBody(JsonElement schema)
    {
        var type = GetString(schema, "type");
        if (type is not null && type != "object")
            throw new NotSupportedException("The tool importer supports object JSON request bodies. Use a custom tool for arrays/primitives.");
        if (schema.TryGetProperty("oneOf", out _) || schema.TryGetProperty("anyOf", out _))
            throw new NotSupportedException("Union request bodies require a custom tool definition.");
    }

    private static AgentToolParam BuildParameter(JsonElement schema, JsonElement root, int depth)
    {
        if (depth <= 0) throw new NotSupportedException("OpenAPI schema nesting exceeds the supported depth.");
        schema = ResolveRef(schema, root) ?? schema;
        if (schema.TryGetProperty("oneOf", out _) || schema.TryGetProperty("anyOf", out _))
            throw new NotSupportedException("Union parameter schemas require a custom tool definition.");
        var param = new AgentToolParam
        {
            Type = GetString(schema, "type") ?? (schema.TryGetProperty("properties", out _) || schema.TryGetProperty("allOf", out _) ? "object" : "string"),
            Description = GetString(schema, "description") ?? string.Empty,
            Format = GetString(schema, "format"),
            Example = ExtractExample(schema),
            EnumValues = ExtractEnum(schema),
        };
        if (param.Type == "object")
        {
            param.Properties = new();
            ExtractObjectProperties(schema, root, param.Properties, GetRequiredNames(schema), depth - 1);
        }
        if (param.Type == "array" && schema.TryGetProperty("items", out var items))
        {
            var item = BuildParameter(items, root, depth - 1);
            param.ItemsType = item.Type;
            param.ItemsDescription = item.Description;
            param.ItemsProperties = item.Properties;
        }
        return param;
    }

    private static void ExtractObjectProperties(
        JsonElement schemaEl,
        JsonElement root,
        Dictionary<string, AgentToolParam> target,
        HashSet<string> required,
        int maxDepth)
    {
        if (maxDepth <= 0) throw new NotSupportedException("OpenAPI schema nesting exceeds the supported depth.");
        EnsureObjectBody(schemaEl);
        required = new HashSet<string>(required);
        required.UnionWith(GetRequiredNames(schemaEl));

        // Handle allOf: merge all sub-schemas
        if (schemaEl.TryGetProperty("allOf", out var allOfEl))
        {
            foreach (var subEl in allOfEl.EnumerateArray())
            {
                var resolved = ResolveRef(subEl, root);
                if (resolved != null)
                    ExtractObjectProperties(resolved.Value, root, target, required, maxDepth - 1);
            }
        }

        if (!schemaEl.TryGetProperty("properties", out var propsEl)) return;

        foreach (var prop in propsEl.EnumerateObject())
        {
            var resolved = ResolveRef(prop.Value, root);
            var propSchema = resolved ?? prop.Value;

            var param = BuildParameter(propSchema, root, maxDepth - 1);
            param.In = "body";
            if (string.IsNullOrEmpty(param.Description)) param.Description = prop.Name;
            param.Required = required.Contains(prop.Name) || (target.TryGetValue(prop.Name, out var inherited) && inherited.Required);

            if (target.TryGetValue(prop.Name, out var previous) && previous.In != "body")
                throw new NotSupportedException($"Body field '{prop.Name}' conflicts with a path/query parameter. Use a custom tool definition.");
            target[prop.Name] = param;
        }
    }

    // ── Response example ─────────────────────────────────────────────────────

    private static object? ExtractResponseExample(
        JsonElement operationEl,
        JsonElement root,
        OpenApiLoadOptions options)
    {
        if (!operationEl.TryGetProperty("responses", out var responsesEl)) return null;

        // Find first 2xx response
        foreach (var resp in responsesEl.EnumerateObject())
        {
            if (!resp.Name.StartsWith('2')) continue;

            var resolvedResp = ResolveRef(resp.Value, root);
            var schema = resolvedResp.HasValue
                ? ExtractJsonSchema(resolvedResp.Value, root)
                : null;

            if (schema == null) continue;

            var resolvedSchema = ResolveRef(schema.Value, root);
            if (resolvedSchema == null) continue;

            return GenerateExampleObject(resolvedSchema.Value, root, options.MaxExampleDepth);
        }

        return null;
    }

    private static object? GenerateExampleObject(JsonElement schema, JsonElement root, int depth)
    {
        if (depth <= 0) return null;

        // Resolve $ref
        var resolved = ResolveRef(schema, root);
        var el = resolved ?? schema;

        var type = GetString(el, "type");

        // allOf → merge
        if (el.TryGetProperty("allOf", out var allOfEl))
        {
            var merged = new Dictionary<string, object?>();
            foreach (var sub in allOfEl.EnumerateArray())
            {
                var r = ResolveRef(sub, root);
                var part = GenerateExampleObject(r ?? sub, root, depth - 1);
                if (part is Dictionary<string, object?> dict)
                    foreach (var kv in dict) merged[kv.Key] = kv.Value;
            }
            return merged.Count > 0 ? merged : null;
        }

        // Object
        if (type == "object" || el.TryGetProperty("properties", out _))
        {
            if (!el.TryGetProperty("properties", out var propsEl)) return new { };
            var obj = new Dictionary<string, object?>();
            foreach (var prop in propsEl.EnumerateObject())
            {
                var r = ResolveRef(prop.Value, root);
                var propEl = r ?? prop.Value;
                // Use inline example if present
                var ex = ExtractExample(propEl);
                obj[prop.Name] = ex != null ? (object?)ex : GenerateExampleObject(propEl, root, depth - 1);
            }
            return obj;
        }

        // Array
        if (type == "array" && el.TryGetProperty("items", out var itemsEl))
        {
            var r = ResolveRef(itemsEl, root);
            var itemExample = GenerateExampleObject(r ?? itemsEl, root, depth - 1);
            return itemExample != null ? new[] { itemExample } : Array.Empty<object>();
        }

        // Primitive: use example, default, or type-based placeholder
        return ExtractExample(el) ?? TypePlaceholder(el);
    }

    private static object? BuildBodyExample(Dictionary<string, AgentToolParam> allParams)
    {
        var body = allParams.Where(kv => kv.Value.In == "body").ToList();
        if (body.Count == 0) return null;

        var dict = new Dictionary<string, object?>();
        foreach (var (name, param) in body)
            dict[name] = param.Example ?? TypePlaceholder(param.Type, param.Format);

        return dict;
    }

    // ── $ref resolution ───────────────────────────────────────────────────────

    private static JsonElement? ResolveRef(JsonElement el, JsonElement root)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("$ref", out var reference))
        {
            var path = reference.GetString();
            if (string.IsNullOrWhiteSpace(path) || !path.StartsWith("#/", StringComparison.Ordinal))
                throw new NotSupportedException("Only local OpenAPI references are supported.");
            if (!visited.Add(path) || visited.Count > 64)
                throw new NotSupportedException("Cyclic OpenAPI reference aliases are not supported.");
            el = root;
            foreach (var raw in path[2..].Split('/'))
            {
                var part = raw.Replace("~1", "/").Replace("~0", "~");
                if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(part, out var next))
                    throw new InvalidOperationException($"OpenAPI reference '{path}' was not found.");
                el = next;
            }
        }
        return el;
    }

    private static JsonElement? ExtractJsonSchema(JsonElement el, JsonElement root)
    {
        // OpenAPI 3.x: content -> application/json -> schema
        if (el.TryGetProperty("content", out var contentEl))
        {
            foreach (var media in contentEl.EnumerateObject())
            {
                if ((media.Name.Equals("application/json", StringComparison.OrdinalIgnoreCase) || media.Name.EndsWith("+json", StringComparison.OrdinalIgnoreCase)) && media.Value.TryGetProperty("schema", out var s))
                    return ResolveRef(s, root) ?? s;
            }
        }

        // Swagger 2.x: schema directly on body parameter
        if (el.TryGetProperty("schema", out var schemaEl))
            return ResolveRef(schemaEl, root) ?? schemaEl;

        return null;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string? ExtractExample(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Undefined) return null;

        if (el.TryGetProperty("example", out var exEl) && exEl.ValueKind != JsonValueKind.Null)
            return exEl.ValueKind == JsonValueKind.String ? exEl.GetString() : exEl.GetRawText();

        if (el.TryGetProperty("default", out var defEl) && defEl.ValueKind != JsonValueKind.Null)
            return defEl.ValueKind == JsonValueKind.String ? defEl.GetString() : defEl.GetRawText();

        return null;
    }

    private static string[]? ExtractEnum(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Undefined) return null;
        if (!el.TryGetProperty("enum", out var enumEl)) return null;

        var values = enumEl.EnumerateArray()
            .Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!)
            .ToArray();

        return values.Length > 0 ? values : null;
    }

    private static HashSet<string> GetRequiredNames(JsonElement schemaEl)
    {
        if (!schemaEl.TryGetProperty("required", out var reqEl))
            return new HashSet<string>();

        return reqEl.EnumerateArray()
            .Where(v => v.ValueKind == JsonValueKind.String)
            .Select(v => v.GetString()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string? GetString(JsonElement el, string key)
    {
        if (el.ValueKind == JsonValueKind.Undefined) return null;
        return el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
    }

    private static bool? GetBool(JsonElement el, string key)
    {
        if (!el.TryGetProperty(key, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    private static List<string> GetTags(JsonElement operationEl)
    {
        if (!operationEl.TryGetProperty("tags", out var tagsEl)) return new();
        return tagsEl.EnumerateArray()
            .Where(t => t.ValueKind == JsonValueKind.String)
            .Select(t => t.GetString()!)
            .ToList();
    }

    private static bool IsHttpMethod(string method) =>
        method is "GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD" or "OPTIONS";

    private static string GenerateOperationId(string method, string path)
    {
        // "patch /api/plantimes/{id}" → "patchPlantimesById"
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => Regex.IsMatch(p, @"^\{.+\}$")
                ? "By" + char.ToUpperInvariant(p[1]) + p[2..^1]
                : char.ToUpperInvariant(p[0]) + p[1..])
            .ToList();

        return method.ToLowerInvariant() + string.Concat(parts);
    }

    private static object? TypePlaceholder(JsonElement el)
    {
        var type = GetString(el, "type") ?? "string";
        var format = GetString(el, "format");
        return TypePlaceholder(type, format);
    }

    private static object? TypePlaceholder(string type, string? format) => type switch
    {
        "integer" or "int32" or "int64" => (object?)0,
        "number" or "float" or "double" => 0.0,
        "boolean" => false,
        "array" => Array.Empty<object>(),
        "string" => format switch
        {
            "date" => DateTime.Today.ToString("yyyy-MM-dd"),
            "date-time" => DateTime.UtcNow.ToString("o"),
            "time" or "HH:mm" => "09:00",
            "uuid" or "guid" => "00000000-0000-0000-0000-000000000000",
            "email" => "user@example.com",
            "uri" or "url" => "https://example.com",
            _ => "string"
        },
        _ => null
    };
}