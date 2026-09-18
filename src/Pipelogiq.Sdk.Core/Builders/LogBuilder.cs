using Microsoft.Extensions.Logging;

using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;

namespace PipelogiqSDK.Builders;

/// <summary>
/// Builder for log payloads.
/// </summary>
public class LogBuilder : MetadataBuilder<LogBuilder>
{
    private readonly LogLevel _logLevel;
    private readonly string _message;

    private LogBuilder(LogLevel logLevel, string message, PipelogiqRunnerOptions? options = null) : base(options)
    {
        _logLevel = logLevel;
        _message = message;
    }

    /// <summary>
    /// Creates log builder.
    /// </summary>
    /// <param name="logLevel">Log level.</param>
    /// <param name="message">Log message.</param>
    /// <returns>Configured log builder.</returns>
    [Obsolete("Pass explicit PipelogiqRunnerOptions. Ambient builder configuration is deprecated.")]
    public static LogBuilder Create(LogLevel logLevel, string message) => new(logLevel, message);

    /// <summary>Creates an application-log builder with explicit connection options.</summary>
    public static LogBuilder Create(LogLevel logLevel, string message, PipelogiqRunnerOptions options)
    {
        return new LogBuilder(logLevel, message, options);
    }

    /// <summary>Unsupported legacy method: application logs cannot carry pipeline context.</summary>
    [Obsolete("Application logs do not support pipeline context. Use AddLabel for classification or a pipeline event for structured context.", true)]
    public LogBuilder AddContextItem(string key, object value) => throw new NotSupportedException("Application logs do not support pipeline context.");

    /// <summary>Unsupported legacy method: application logs cannot carry sensitive pipeline context.</summary>
    [Obsolete("Application logs do not support sensitive pipeline context. Do not put secrets in log labels.", true)]
    public LogBuilder AddSensitiveContextItem(string key, object value) => throw new NotSupportedException("Application logs do not support pipeline context.");

    /// <summary>
    /// Builds log payload.
    /// </summary>
    /// <returns>Log DTO payload.</returns>
    public LogDto Build()
    {
        var key = RequireApiKey();
        return new LogDto
        {
            ApiKey = key,
            Message = _message,
            LogLevel = _logLevel.ToString(),
            Keywords = Keywords,
            Created = DateTime.UtcNow,
        };
    }

    /// <summary>
    /// Sends log payload to API.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    public async Task SendAsync(CancellationToken ct = default)
    {
        await ApiClient.PostLogAsync(Build(), ct);
    }
}