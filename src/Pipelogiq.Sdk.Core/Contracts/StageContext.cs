using PipelogiqSDK.Abstractions;
using PipelogiqSDK.StageHelper;

namespace PipelogiqSDK.Contracts;

/// <summary>
/// Default implementation of <see cref="IStageContext"/>.
/// </summary>
public class StageContext : IStageContext, IStageExecutionContext
{
    /// <inheritdoc />
    public int? PipelineId { get; set; }

    /// <inheritdoc />
    public int? StageId { get; set; }

    /// <inheritdoc />
    public DateTime? CreatedTime { get; set; }

    /// <inheritdoc />
    public string? Status { get; init; }

    /// <inheritdoc />
    public Dictionary<string, object>? Payload { get; set; }

    /// <inheritdoc />
    public string? ExecutionId { get; set; }

    /// <inheritdoc />
    public int? Attempt { get; set; }

    /// <inheritdoc />
    public string? IdempotencyKey { get; set; }

    /// <inheritdoc />
    public int? TimeoutSeconds { get; set; }

    /// <inheritdoc />
    public CancellationToken CancellationToken { get; set; }

    /// <inheritdoc />
    public string? Traceparent { get; set; }

    /// <inheritdoc />
    public string? Tracestate { get; set; }

    /// <inheritdoc />
    public string? TraceId { get; set; }

    /// <inheritdoc />
    public string? SpanId { get; set; }

    /// <summary>
    /// Gets or sets stage logger used during execution.
    /// </summary>
    public PipelineLogger? Logger { get; set; }

    // Sensitivity follows the key even if its value is replaced during execution.
    internal object MutationSync { get; } = new();
    internal HashSet<string> SensitiveKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
}