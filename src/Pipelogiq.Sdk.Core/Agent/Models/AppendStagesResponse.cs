using PipelogiqSDK.Contracts;

namespace PipelogiqSDK.Agent.Models;

/// <summary>
/// Response from appending stages to a pipeline.
/// </summary>
/// <remarks>
/// See <see cref="AppendStagesRequest"/> for why this lives in the core package.
/// </remarks>
public class AppendStagesResponse
{
    /// <summary>The appended stages with their assigned IDs.</summary>
    public List<StageDto> Stages { get; set; } = new();
}
