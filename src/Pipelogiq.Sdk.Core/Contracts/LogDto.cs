namespace PipelogiqSDK.Contracts;

/// <summary>
/// Log payload DTO.
/// </summary>
public class LogDto
{
    /// <summary>
    /// Gets or sets API key.
    /// </summary>
    public string ApiKey { get; set; } = null!;

    /// <summary>
    /// Gets or sets creation timestamp in UTC.
    /// </summary>
    public DateTime? Created { get; set; }

    /// <summary>
    /// Gets or sets log message.
    /// </summary>
    public string? Message { get; set; }

    /// <summary>
    /// Gets or sets log level.
    /// </summary>
    public string? LogLevel { get; set; }

    /// <summary>
    /// Gets or sets attached keywords.
    /// </summary>
    public List<KeywordDto>? Keywords { get; set; }

    /// <summary>Classification labels; aliases the existing Keywords wire representation.</summary>
    [Newtonsoft.Json.JsonIgnore]
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<LabelDto>? Labels
    {
        get => Keywords;
        set => Keywords = value?.Select(label => label as KeywordDto ?? new KeywordDto { Key = label.Key, Value = label.Value }).ToList();
    }
}