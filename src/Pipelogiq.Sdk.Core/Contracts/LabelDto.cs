namespace PipelogiqSDK.Contracts;

/// <summary>A classification label used by the dashboard and policy selectors.</summary>
public class LabelDto
{
    /// <summary>The classification key.</summary>
    public string Key { get; set; } = null!;

    /// <summary>The classification value. Labels must not contain secrets.</summary>
    public string Value { get; set; } = null!;
}