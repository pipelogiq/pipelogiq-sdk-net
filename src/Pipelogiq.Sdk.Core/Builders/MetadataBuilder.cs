using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.Execution;

namespace PipelogiqSDK.Builders;

/// <summary>Authentication and classification shared by pipeline and application-log builders.</summary>
public abstract class MetadataBuilder<TSelf> : IDisposable where TSelf : MetadataBuilder<TSelf>
{
    /// <summary>The API key used by this builder; independent of other builders and clients.</summary>
    protected string? ApiKey;
    /// <summary>Classification labels in the legacy wire representation.</summary>
    protected readonly List<KeywordDto> Keywords = new();
    /// <summary>The HTTP transport owned by this builder.</summary>
    protected PipelogiqApiClient ApiClient;

    /// <summary>Initializes credentials and an owned transport from explicit options or the deprecated single-application fallback.</summary>
    protected MetadataBuilder(PipelogiqRunnerOptions? options = null)
    {
        var effective = options ?? GlobalRunnerContext.ResolveLegacyOptions();
        ApiKey = effective.ApiKey;
        ApiClient = new PipelogiqApiClient(effective);
    }

    /// <summary>Overrides authentication for subsequent requests from this builder.</summary>
    public virtual TSelf SetApiKey(string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ApiKey = apiKey;
        return (TSelf)this;
    }

    /// <summary>Adds a classification label. The compatible wire field remains pipelineKeywords/keywords.</summary>
    public virtual TSelf AddLabel(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        Keywords.Add(new KeywordDto { Key = key, Value = value });
        return (TSelf)this;
    }

    /// <summary>Legacy spelling of AddLabel; the same label storage and wire representation are used.</summary>
    [Obsolete("Use AddLabel(key, value). The wire contract and existing policies are unchanged.")]
    public virtual TSelf AddKeyword(string key, string value) => AddLabel(key, value);

    /// <summary>Disposes the transport owned by this builder. Builders may be reused until disposed.</summary>
    public virtual void Dispose()
    {
        ApiClient.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Returns the configured API key or throws when authentication is missing.</summary>
    protected string RequireApiKey()
    {
        if (string.IsNullOrWhiteSpace(ApiKey))
            throw new InvalidOperationException("API key is required; pass explicit PipelogiqRunnerOptions or call SetApiKey().");
        return ApiKey;
    }
}