using PipelogiqSDK.Contracts;

namespace PipelogiqSDK.Agent.Models;

/// <summary>
/// Request to append stages to a running pipeline.
/// </summary>
/// <remarks>
/// This DTO lives in the core package, not the agent one, because
/// <see cref="Api.PipelogiqApiClient"/> exposes the append-stages route and the
/// core must not depend on the agent. The namespace is unchanged, so existing
/// code keeps compiling.
/// </remarks>
public class AppendStagesRequest
{
    /// <summary>Stages to append, in execution order.</summary>
    public List<StageInfo> Stages { get; set; } = new();
}
