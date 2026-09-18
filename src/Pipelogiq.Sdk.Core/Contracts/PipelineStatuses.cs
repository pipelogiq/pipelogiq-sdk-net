namespace PipelogiqSDK.Contracts;

/// <summary>
/// Well-known pipeline status values returned by Pipelogiq.
/// </summary>
public static class PipelineStatuses
{
    /// <summary>Not started.</summary>
    public const string NotStarted = "NotStarted";
    /// <summary>Pending.</summary>
    public const string Pending = "Pending";
    /// <summary>Running.</summary>
    public const string Running = "Running";
    /// <summary>Paused.</summary>
    public const string Paused = "Paused";
    /// <summary>Completed.</summary>
    public const string Completed = "Completed";
    /// <summary>Failed.</summary>
    public const string Failed = "Failed";
    /// <summary>Cancelled.</summary>
    public const string Cancelled = "Cancelled";

    /// <summary>Returns whether a status represents a terminal pipeline state.</summary>
    public static bool IsTerminal(string? status)
    {
        return string.Equals(status, Completed, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(status, Failed, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(status, Cancelled, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(status, "Canceled", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Well-known stage status values returned by Pipelogiq.
/// </summary>
public static class StageStatuses
{
    /// <summary>Not started.</summary>
    public const string NotStarted = "NotStarted";
    /// <summary>Running.</summary>
    public const string Running = "Running";
    /// <summary>Pending.</summary>
    public const string Pending = "Pending";
    /// <summary>Retry scheduled.</summary>
    public const string RetryScheduled = "RetryScheduled";
    /// <summary>Throttled.</summary>
    public const string Throttled = "Throttled";
    /// <summary>Waiting for approval.</summary>
    public const string WaitingForApproval = "WaitingForApproval";
    /// <summary>Completed.</summary>
    public const string Completed = "Completed";
    /// <summary>Failed.</summary>
    public const string Failed = "Failed";
    /// <summary>Skipped.</summary>
    public const string Skipped = "Skipped";

    /// <summary>Returns whether a status represents a terminal stage state.</summary>
    public static bool IsTerminal(string? status)
    {
        return string.Equals(status, Completed, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(status, Failed, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(status, Skipped, StringComparison.OrdinalIgnoreCase);
    }
}