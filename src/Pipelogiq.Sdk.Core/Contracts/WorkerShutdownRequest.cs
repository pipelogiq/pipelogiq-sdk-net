using Newtonsoft.Json;

namespace PipelogiqSDK.Contracts;

/// <summary>Worker shutdown payload.</summary>
public class WorkerShutdownRequest
{
    /// <summary>Identity of the worker announcing shutdown.</summary>
    [JsonProperty("workerId")]
    public string WorkerId { get; set; } = null!;

    /// <summary>The reason for the worker shutdown.</summary>
    [JsonProperty("reason")]
    public string? Reason { get; set; }

    /// <summary>Ignored legacy state field; the server sets the stopped state.</summary>
    [Obsolete("Use Reason. The server determines the stopped state.")]
    [JsonIgnore]
    public string? State { get; set; }

    /// <summary>Legacy alias of Reason; this alias is not emitted on the wire.</summary>
    [Obsolete("Use Reason.")]
    [JsonIgnore]
    public string? Message { get => Reason; set => Reason = value; }

    /// <summary>Ignored legacy metadata field; use a worker event for structured diagnostics.</summary>
    [Obsolete("Shutdown metadata is not supported; send a worker event before shutdown.")]
    [JsonIgnore]
    public Dictionary<string, object?>? Metadata { get; set; }
}