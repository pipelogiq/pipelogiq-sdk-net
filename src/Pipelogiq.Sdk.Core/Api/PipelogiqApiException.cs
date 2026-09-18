using System.Net;

namespace PipelogiqSDK.Api;

/// <summary>An API error whose loggable message does not include response payloads or headers.</summary>
public sealed class PipelogiqApiException : HttpRequestException
{
    /// <summary>Diagnostic response text, capped at 8 KiB. May contain sensitive data; do not log automatically.</summary>
    public string ResponseBody { get; }

    internal PipelogiqApiException(HttpStatusCode statusCode, string responseBody)
        : base($"Pipelogiq request failed with status code {(int)statusCode} ({statusCode}).", null, statusCode)
        => ResponseBody = responseBody.Length > 8192 ? responseBody[..8192] : responseBody;
}