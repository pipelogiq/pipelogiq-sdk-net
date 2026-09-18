namespace PipelogiqSDK.Contracts;

/// <summary>
/// Represents a typed context value.
/// </summary>
public class ContextItem
{
    /// <summary>
    /// Gets or sets context key.
    /// </summary>
    public string Key { get; set; } = null!;

    /// <summary>
    /// Gets or sets serialized value.
    /// </summary>
    public string Value { get; set; } = null!;

    /// <summary>
    /// Gets or sets CLR type name of the value.
    /// </summary>
    public string ValueType { get; set; } = null!;

    /// <summary>
    /// Gets or sets whether the value must be redacted from logs and status responses.
    /// </summary>
    [Newtonsoft.Json.JsonProperty("isSensitive")]
    public bool IsSensitive { get; set; }

    /// <summary>Removes this key when applying an execution context patch.</summary>
    [Newtonsoft.Json.JsonProperty("isDeleted")]
    public bool IsDeleted { get; set; }
}