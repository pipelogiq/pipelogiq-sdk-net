namespace PipelogiqSDK.Agent.Models;

/// <summary>
/// Request to resume a stage waiting for external approval.
/// </summary>
/// <remarks>
/// See <see cref="AppendStagesRequest"/> for why this lives in the core package.
/// </remarks>
public class ResumeStageRequest
{
    /// <summary>Whether the pending action was approved.</summary>
    public bool Approved { get; set; }

    /// <summary>Optional reason for rejection.</summary>
    public string? RejectionReason { get; set; }
}
