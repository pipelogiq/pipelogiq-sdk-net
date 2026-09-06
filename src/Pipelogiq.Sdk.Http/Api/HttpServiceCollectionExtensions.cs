using Microsoft.Extensions.DependencyInjection;
using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Http.Runner;

namespace PipelogiqSDK.Http.Api;

/// <summary>
/// Dependency injection registration helpers for the HTTP worker runtime.
/// </summary>
public static class HttpServiceCollectionExtensions
{
    /// <summary>
    /// Registers Pipelogiq services with the HTTP <see cref="HttpPipelineRunner"/>
    /// and no broker client.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="runnerOptions">Runner options.</param>
    /// <returns>Updated service collection.</returns>
    public static IServiceCollection AddPipelogiqHttpWorker(
        this IServiceCollection services,
        PipelogiqRunnerOptions runnerOptions)
    {
        services.AddPipelogiqCore(runnerOptions);
        services.AddSingleton<HttpPipelineRunner>();
        return services;
    }
}
