namespace PipelogiqSDK.Contracts;

/// <summary>
/// Well-known structured stage error codes.
/// </summary>
public static class StageErrorCodes
{
    /// <summary>Timeout.</summary>
    public const string Timeout = "TIMEOUT";
    /// <summary>Upstream error.</summary>
    public const string UpstreamError = "UPSTREAM_ERROR";
    /// <summary>Rate limit exceeded.</summary>
    public const string RateLimitExceeded = "RATE_LIMIT_EXCEEDED";
    /// <summary>Transport unavailable.</summary>
    public const string TransportUnavailable = "TRANSPORT_UNAVAILABLE";
    /// <summary>Business rejected.</summary>
    public const string BusinessRejected = "BUSINESS_REJECTED";
    /// <summary>Validation error.</summary>
    public const string ValidationError = "VALIDATION_ERROR";
    /// <summary>Invalid state.</summary>
    public const string InvalidState = "INVALID_STATE";
    /// <summary>Missing required data.</summary>
    public const string MissingRequiredData = "MISSING_REQUIRED_DATA";
}