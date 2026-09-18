using Microsoft.Extensions.DependencyInjection;

using PipelogiqSDK.Configuration;
using PipelogiqSDK.Execution;

namespace PipelogiqSDK.Api;

/// <summary>
/// Dependency injection helpers that do not depend on a transport.
/// </summary>
/// <remarks>
/// A consumer normally calls <c>AddPipelogiq</c> from the AMQP package or
/// <c>AddPipelogiqHttpWorker</c> from the HTTP package; both build on this.
/// Call it directly when you want the API client and builders without a worker
/// runtime at all — a service that only creates pipelines, for example.
/// </remarks>
public static class CoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers the transport-agnostic Pipelogiq services: options, the API
    /// client, and the stage executor.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="runnerOptions">Runner options.</param>
    /// <returns>Updated service collection.</returns>
    public static IServiceCollection AddPipelogiqCore(
        this IServiceCollection services,
        PipelogiqRunnerOptions runnerOptions)
    {
        ArgumentNullException.ThrowIfNull(runnerOptions);

        if (string.IsNullOrWhiteSpace(runnerOptions.ApiKey))
        {
            throw new ArgumentNullException(nameof(runnerOptions.ApiKey));
        }

        if (string.IsNullOrWhiteSpace(runnerOptions.ApiUrl))
        {
            throw new ArgumentNullException(nameof(runnerOptions.ApiUrl));
        }

        services.AddSingleton(runnerOptions);
        // The API client rides on IHttpClientFactory: pooled connections, handler rotation
        // for DNS changes, and no socket exhaustion from long-lived hosts.
        services
            .AddHttpClient<PipelogiqApiClient>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() =>
            {
                var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2), UseCookies = false, AllowAutoRedirect = false };
                if (runnerOptions.AllowInsecureServerCertificate)
                    handler.SslOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
                return handler;
            });
        services.AddTransient<StageExecutor>();

        GlobalRunnerContext.Register(runnerOptions);

        return services;
    }

    /// <summary>
    /// Stores a deprecated fallback API key only for builders created without explicit options.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="token">Bearer token.</param>
    /// <returns>Updated service collection.</returns>
    [Obsolete("Pass ApiKey in explicit PipelogiqRunnerOptions. This legacy fallback applies only to builders without options.")]
    public static IServiceCollection AddPipelogiqToken(this IServiceCollection services, string token)
    {
        GlobalRunnerContext.SetLegacyToken(token);
        return services;
    }
}