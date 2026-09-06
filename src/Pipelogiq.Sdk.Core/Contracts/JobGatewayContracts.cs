namespace PipelogiqSDK.Contracts;

/// <summary>
/// Body of POST /jobs/pull.
/// </summary>
public class PullJobRequest
{
    /// <summary>
    /// Gets or sets the StageNext queue to pull from. It must belong to the
    /// authenticated application: any other queue is refused with 403.
    /// </summary>
    public string Queue { get; set; } = null!;

    /// <summary>
    /// Gets or sets how long the server waits for a message before answering
    /// 204, in seconds. Zero, the default, answers immediately.
    /// </summary>
    public int WaitSeconds { get; set; }
}

/// <summary>
/// One delivery from the HTTP job gateway.
/// </summary>
public class PullJobResponse
{
    /// <summary>
    /// Gets or sets the in-flight token. It is the handle for /jobs/ack, not a
    /// lease: acquire the stage lease separately before executing.
    /// </summary>
    public string Token { get; set; } = null!;

    /// <summary>Gets or sets the queue the message came from.</summary>
    public string Queue { get; set; } = null!;

    /// <summary>Gets or sets the broker message id, when the broker supplied one.</summary>
    public string? MessageId { get; set; }

    /// <summary>Gets or sets the stage job.</summary>
    public StageNextDto Payload { get; set; } = null!;
}

/// <summary>
/// Body of POST /jobs/ack.
/// </summary>
public class AckJobRequest
{
    /// <summary>Gets or sets the in-flight token from the pull.</summary>
    public string Token { get; set; } = null!;

    /// <summary>
    /// Gets or sets whether to return the message to the queue instead of
    /// acknowledging it.
    /// </summary>
    public bool Requeue { get; set; }
}

/// <summary>
/// Acknowledgement that a stage result was queued.
/// </summary>
/// <remarks>
/// Acceptance says nothing about the outcome: fencing and retry evaluation
/// happen in the worker process that consumes the StageResult queue.
/// </remarks>
public class StageResultAcceptedResponse
{
    /// <summary>Gets or sets whether the result was queued.</summary>
    public bool Accepted { get; set; }

    /// <summary>Gets or sets the stage the result belongs to.</summary>
    public int StageId { get; set; }

    /// <summary>Gets or sets the execution the result belongs to.</summary>
    public string? ExecutionId { get; set; }
}
