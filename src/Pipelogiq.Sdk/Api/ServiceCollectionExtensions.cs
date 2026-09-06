using Microsoft.Extensions.DependencyInjection;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Runner;

namespace PipelogiqSDK.Api;

/// <summary>
/// Dependency injection registration helpers for the AMQP worker runtime.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers Pipelogiq services, including the AMQP <see cref="PipelineRunner"/>.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="runnerOptions">Runner options.</param>
    /// <returns>Updated service collection.</returns>
    public static IServiceCollection AddPipelogiq(
        this IServiceCollection services,
        PipelogiqRunnerOptions runnerOptions)
    {
        services.AddPipelogiqCore(runnerOptions);
        services.AddTransient<PipelineRunner>();
        return services;
    }
}
