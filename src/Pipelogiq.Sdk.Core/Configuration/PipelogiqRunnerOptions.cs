namespace PipelogiqSDK.Configuration;

/// <summary>
/// Runner options for Pipelogiq worker and builders.
/// </summary>
public class PipelogiqRunnerOptions
{
    private int _maxConcurrency = 4;

    /// <summary>
    /// Maximum number of deliveries processed concurrently by one worker, shared across all handlers.
    /// Default: 4. Set to 1 for sequential execution. AMQP also respects the server's prefetch limit.
    /// Configure before starting the worker. Shared handler instances must support concurrent calls.
    /// </summary>
    public int MaxConcurrency
    {
        get => _maxConcurrency;
        set
        {
            if (value is < 1 or > ushort.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(value), "MaxConcurrency must be between 1 and 65535.");
            _maxConcurrency = value;
        }
    }

    /// <summary>
    /// Gets or sets API key used for authenticated API calls.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Gets or sets API base URL.
    /// </summary>
    public string ApiUrl { get; set; } = "http://localhost:8081";

    /// <summary>
    /// Allows an invalid HTTPS server certificate. Disabled by default.
    /// Use only for explicitly isolated local development environments.
    /// </summary>
    /// <remarks>
    /// Disables TLS certificate validation for the API connection. Development only:
    /// with this on, any host that answers on the URL is trusted.
    /// </remarks>
    public bool AllowInsecureServerCertificate { get; set; }

    /// <summary>
    /// Per-request timeout for API calls. Long-poll pulls add their wait duration to this budget.
    /// For an externally supplied HttpClient, its own Timeout is an additional upper bound; use InfiniteTimeSpan there.
    /// </summary>
    public TimeSpan ApiTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets worker name reported to control plane.
    /// </summary>
    public string? WorkerName { get; set; }

    /// <summary>
    /// Gets or sets worker instance identifier.
    /// </summary>
    public string? InstanceId { get; set; }

    /// <summary>
    /// Gets or sets worker version.
    /// </summary>
    public string? WorkerVersion { get; set; }

    /// <summary>
    /// Gets or sets deployment environment name.
    /// </summary>
    public string? Environment { get; set; }

    /// <summary>
    /// Gets or sets capability flags advertised during bootstrap.
    /// </summary>
    public Dictionary<string, bool>? Capabilities { get; set; }

    /// <summary>
    /// Gets or sets worker metadata sent during bootstrap.
    /// </summary>
    public Dictionary<string, string>? Metadata { get; set; }

    /// <summary>
    /// Gets or sets queue provisioning behavior.
    /// </summary>
    public QueueProvisioningMode QueueProvisioningMode { get; set; } = QueueProvisioningMode.AssertOnly;

    /// <summary>
    /// Maximum time to wait for in-flight stage handlers to complete during shutdown.
    /// Default: 30 seconds.
    /// </summary>
    public TimeSpan DrainGracePeriod { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets legacy application identifier.
    /// </summary>
    [Obsolete("AppId is server-provided from /workers/bootstrap and no longer required in runner options.")]
    public string? AppId { get; set; }
}
