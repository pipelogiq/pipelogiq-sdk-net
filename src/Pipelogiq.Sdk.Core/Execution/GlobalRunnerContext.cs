using PipelogiqSDK.Configuration;

namespace PipelogiqSDK.Execution;

/// <summary>Deprecated compatibility fallback for builders without explicit options. Never used by API clients.</summary>
internal static class GlobalRunnerContext
{
    private static readonly object Gate = new();
    private static PipelogiqRunnerOptions? _options;
    private static string? _token;
    private static bool _ambiguous;

    internal static void Register(PipelogiqRunnerOptions options)
    {
        lock (Gate)
        {
            if (_options != null && (_options.ApiKey != options.ApiKey || _options.ApiUrl != options.ApiUrl
                || _options.ApiTimeout != options.ApiTimeout || _options.AllowInsecureServerCertificate != options.AllowInsecureServerCertificate))
                _ambiguous = true;
            _options ??= Snapshot(options);
        }
    }

    internal static void SetLegacyToken(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        lock (Gate)
        {
            if (_token != null && _token != token) _ambiguous = true;
            _token ??= token;
        }
    }

    internal static PipelogiqRunnerOptions ResolveLegacyOptions()
    {
        lock (Gate)
        {
            if (_ambiguous) throw new InvalidOperationException("Multiple Pipelogiq configurations were registered. Pass explicit options to the builder.");
            var options = Snapshot(_options ?? new PipelogiqRunnerOptions());
            options.ApiKey ??= _token;
            return options;
        }
    }

    private static PipelogiqRunnerOptions Snapshot(PipelogiqRunnerOptions options) => new()
    {
        ApiKey = options.ApiKey,
        ApiUrl = options.ApiUrl,
        ApiTimeout = options.ApiTimeout,
        AllowInsecureServerCertificate = options.AllowInsecureServerCertificate,
    };
}