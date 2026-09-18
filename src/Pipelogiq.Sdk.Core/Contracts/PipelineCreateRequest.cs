using Newtonsoft.Json;

namespace PipelogiqSDK.Contracts;

/// <summary>A stage creation payload, without response-only stage and pipeline identifiers.</summary>
public sealed class StageCreateRequest
{
    /// <summary>Display name of the stage.</summary>
    public string? StageName { get; set; }
    /// <summary>Registered handler name used for dispatch.</summary>
    public string? StageHandlerName { get; set; }
    /// <summary>Stage input encoded as a JSON string, matching the server creation contract.</summary>
    public string? Input { get; set; }
    /// <summary>Optional execution and retry settings.</summary>
    public StageOptions? Options { get; set; }
    /// <summary>Whether the stage represents an event handler.</summary>
    public bool? IsEvent { get; set; }
}

/// <summary>A stored business definition. Credentials and execution traces do not belong in a schedule.</summary>
public class ScheduleDefinition
{
    /// <summary>Name assigned to pipelines created from this definition.</summary>
    public string Name { get; set; } = null!;
    /// <summary>Ordered stages to create.</summary>
    public List<StageCreateRequest>? Stages { get; set; }
    /// <summary>Classification labels under the existing server wire field; use Labels in new code.</summary>
    public List<KeywordDto>? PipelineKeywords { get; set; }

    /// <summary>Classification labels; aliases the existing PipelineKeywords wire representation.</summary>
    [Newtonsoft.Json.JsonIgnore]
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<LabelDto>? Labels
    {
        get => PipelineKeywords;
        set => PipelineKeywords = value?.Select(label => label as KeywordDto ?? new KeywordDto { Key = label.Key, Value = label.Value }).ToList();
    }
    /// <summary>Business context copied into each created pipeline; sensitive values are masked in public responses.</summary>
    public List<ContextItem>? PipelineContextItems { get; set; }

    /// <summary>Converts legacy definition DTOs while discarding credentials and runtime metadata.</summary>
    public static implicit operator ScheduleDefinition(PipelineDto pipeline)
        => Api.PipelineRequestMapper.ToScheduleDefinition(pipeline);
}

/// <summary>The create-pipeline wire contract. Authentication is omitted for idempotent creation.</summary>
public sealed class PipelineCreateRequest : ScheduleDefinition
{
    /// <summary>Legacy pipeline-creation authentication field; omitted for idempotent creation and stored schedules.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string? ApiKey { get; set; }
    /// <summary>Application-scoped idempotency key used by the idempotent creation endpoint.</summary>
    [JsonProperty("idempotencyKey", NullValueHandling = NullValueHandling.Ignore)]
    public string? IdempotencyKey { get; set; }
}