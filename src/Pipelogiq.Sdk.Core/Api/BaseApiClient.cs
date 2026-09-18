using System.Net.Http.Headers;
using System.Text;

using Newtonsoft.Json;

namespace PipelogiqSDK.Api;

/// <summary>Reusable HTTP transport with request-scoped authentication and cancellation.</summary>
public abstract class BaseApiClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly string _baseUrl;
    private readonly string? _apiKey;
    private readonly TimeSpan _timeout;
    private string? _bearerToken;
    private static readonly Lazy<HttpMessageHandler> SecureHandler = new(() => CreateHandler(false));
    private static readonly Lazy<HttpMessageHandler> InsecureHandler = new(() => CreateHandler(true));

    /// <summary>The caller owns an externally supplied client. Its own timeout is an additional upper bound.</summary>
    protected BaseApiClient(HttpClient httpClient, string baseUrl, string? apiKey = null, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("An absolute HTTP or HTTPS API URL is required.", nameof(baseUrl));
        _httpClient = httpClient;
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey;
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        if (_timeout != Timeout.InfiniteTimeSpan && (_timeout <= TimeSpan.Zero || _timeout.TotalMilliseconds > uint.MaxValue - 1))
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be positive or infinite.");
    }

    /// <summary>Creates an owned client on a shared connection pool, or an owned supplied handler.</summary>
    protected BaseApiClient(string baseUrl, string? apiKey = null, HttpMessageHandler? handler = null,
        bool allowInsecureServerCertificate = false, TimeSpan? timeout = null)
        : this(new HttpClient(handler ?? (allowInsecureServerCertificate ? InsecureHandler.Value : SecureHandler.Value),
            disposeHandler: handler != null)
        { Timeout = Timeout.InfiniteTimeSpan }, baseUrl, apiKey, timeout)
    {
        _ownsClient = true;
    }

    private static HttpMessageHandler CreateHandler(bool allowInsecureServerCertificate)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            UseCookies = false,
            AllowAutoRedirect = false,
        };
        if (allowInsecureServerCertificate)
            handler.SslOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
        return handler;
    }

    /// <summary>Sets an explicit bearer token for this API client only.</summary>
    protected void SetBearerToken(string token) => _bearerToken = token;

    /// <summary>Sends a GET request and deserializes its JSON response.</summary>
    protected Task<T> GetAsync<T>(string requestUri, CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? headers = null)
        => SendAsync<T>(HttpMethod.Get, requestUri, null, ct, headers);

    /// <summary>Sends a JSON POST request with an optional extra timeout budget, and deserializes its response.</summary>
    protected Task<T> PostAsync<T>(string requestUri, object content, CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? headers = null, TimeSpan? additionalTimeout = null)
        => SendAsync<T>(HttpMethod.Post, requestUri, content, ct, headers, additionalTimeout);

    /// <summary>Sends a JSON POST request whose success response body is ignored.</summary>
    protected async Task PostAsync(string requestUri, object content, CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? headers = null)
        => await SendAsync<object?>(HttpMethod.Post, requestUri, content, ct, headers, readResponse: false);

    /// <summary>Sends a JSON PUT request and deserializes its response.</summary>
    protected Task<T> PutAsync<T>(string requestUri, object content, CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? headers = null)
        => SendAsync<T>(HttpMethod.Put, requestUri, content, ct, headers);

    /// <summary>Sends a DELETE request whose success response body is ignored.</summary>
    protected async Task DeleteAsync(string requestUri, CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? headers = null)
        => await SendAsync<object?>(HttpMethod.Delete, requestUri, null, ct, headers, readResponse: false);

    private async Task<T> SendAsync<T>(HttpMethod method, string requestUri, object? content, CancellationToken ct,
        IReadOnlyDictionary<string, string>? headers, TimeSpan? additionalTimeout = null, bool readResponse = true)
    {
        ct.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (_timeout != Timeout.InfiniteTimeSpan)
        {
            var budget = _timeout + (additionalTimeout ?? TimeSpan.Zero);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Min(budget.TotalMilliseconds, uint.MaxValue - 1)));
        }
        using var request = new HttpRequestMessage(method, $"{_baseUrl}/{requestUri.TrimStart('/')}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        // An empty explicit header also suppresses an unrelated default on a caller-owned HttpClient.
        request.Headers.TryAddWithoutValidation("X-API-Key", _apiKey ?? string.Empty);
        request.Headers.TryAddWithoutValidation("Authorization", string.IsNullOrWhiteSpace(_bearerToken) ? string.Empty : $"Bearer {_bearerToken}");
        if (headers != null)
            foreach (var (key, value) in headers)
            {
                request.Headers.Remove(key);
                request.Headers.TryAddWithoutValidation(key, value);
            }
        if (content != null)
            request.Content = new StringContent(SdkJsonSerializer.Serialize(content), Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
        var body = readResponse || !response.IsSuccessStatusCode
            ? await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false) : string.Empty;
        if (!response.IsSuccessStatusCode)
            throw new PipelogiqApiException(response.StatusCode, body);
        if (!readResponse || response.StatusCode == System.Net.HttpStatusCode.NoContent || string.IsNullOrWhiteSpace(body))
            return default!;
        return JsonConvert.DeserializeObject<T>(body)!;
    }

    /// <summary>Disposes only the client and handler owned by this instance.</summary>
    public void Dispose()
    {
        if (_ownsClient) _httpClient.Dispose();
        GC.SuppressFinalize(this);
    }
}