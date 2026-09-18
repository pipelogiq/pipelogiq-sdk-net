using Microsoft.Extensions.DependencyInjection;

using PipelogiqSDK.Agent.Extensions;
using PipelogiqSDK.Agent.Services;

using StackExchange.Redis;

namespace PipelogiqSDK.Redis;

/// <summary>
/// Extension methods to register Redis-backed agent stores.
/// Call after <c>AddPipelogiqAgent()</c>.
/// </summary>
public static class RedisAgentStoreExtensions
{
    /// <summary>
    /// Replaces the default in-memory session store with a Redis-backed implementation.
    /// Concurrent saves replace whole histories; serialize writes per session in the application.
    /// </summary>
    /// <param name="builder">Agent builder returned by AddPipelogiqAgent().</param>
    /// <param name="services">Service collection (same one used by AddPipelogiqAgent).</param>
    /// <param name="connectionString">Redis connection string, e.g. "localhost:6379".</param>
    /// <param name="sessionTtl">How long a session survives after its last save (loads do not refresh TTL). Default: 2 hours.</param>
    /// <param name="keyPrefix">Optional application/tenant namespace. Use consistently on all workers; changing it selects different stored data.</param>
    /// <returns>The agent builder for further chaining.</returns>
    public static AgentBuilder UseRedisSessionStore(
        this AgentBuilder builder,
        IServiceCollection services,
        string connectionString,
        TimeSpan? sessionTtl = null,
        string keyPrefix = "pipelogiq")
    {
        var key = RegisterOwnedConnection(services, connectionString);
        services.AddSingleton<IAgentSessionStore>(
            sp => new RedisAgentSessionStore(sp.GetRequiredKeyedService<IConnectionMultiplexer>(key), sessionTtl, keyPrefix));
        return builder;
    }

    /// <summary>
    /// Replaces the default in-memory session store with a Redis-backed implementation,
    /// using an already-registered <see cref="IConnectionMultiplexer"/>.
    /// </summary>
    public static AgentBuilder UseRedisSessionStore(
        this AgentBuilder builder,
        IServiceCollection services,
        TimeSpan? sessionTtl = null,
        string keyPrefix = "pipelogiq")
    {
        services.AddSingleton<IAgentSessionStore>(
            sp => new RedisAgentSessionStore(sp.GetRequiredService<IConnectionMultiplexer>(), sessionTtl, keyPrefix));
        return builder;
    }

    /// <summary>
    /// Replaces the default in-memory memory store with a Redis-backed implementation.
    /// </summary>
    /// <param name="builder">Agent builder.</param>
    /// <param name="services">Service collection.</param>
    /// <param name="connectionString">Redis connection string.</param>
    /// <param name="entryTtl">Optional TTL for memory entries. Null means no expiry.</param>
    /// <param name="keyPrefix">Optional application/tenant namespace. Use consistently on all workers; changing it selects different stored data.</param>
    public static AgentBuilder UseRedisMemoryStore(
        this AgentBuilder builder,
        IServiceCollection services,
        string connectionString,
        TimeSpan? entryTtl = null,
        string keyPrefix = "pipelogiq")
    {
        var key = RegisterOwnedConnection(services, connectionString);

        services.AddSingleton<IAgentMemoryStore>(
            sp => new RedisAgentMemoryStore(sp.GetRequiredKeyedService<IConnectionMultiplexer>(key), entryTtl, keyPrefix));
        return builder;
    }

    /// <summary>
    /// Registers both Redis session store and Redis memory store in one call.
    /// </summary>
    public static AgentBuilder UseRedisStores(
        this AgentBuilder builder,
        IServiceCollection services,
        string connectionString,
        TimeSpan? sessionTtl = null,
        TimeSpan? memoryEntryTtl = null,
        string keyPrefix = "pipelogiq")
    {
        var key = RegisterOwnedConnection(services, connectionString);
        services.AddSingleton<IAgentSessionStore>(
            sp => new RedisAgentSessionStore(sp.GetRequiredKeyedService<IConnectionMultiplexer>(key), sessionTtl, keyPrefix));
        services.AddSingleton<IAgentMemoryStore>(
            sp => new RedisAgentMemoryStore(sp.GetRequiredKeyedService<IConnectionMultiplexer>(key), memoryEntryTtl, keyPrefix));
        return builder;
    }
    /// <summary>Uses an explicitly registered connection for memory. Its registration controls ownership.</summary>
    public static AgentBuilder UseRedisMemoryStore(this AgentBuilder builder, IServiceCollection services,
        TimeSpan? entryTtl = null, string keyPrefix = "pipelogiq")
    {
        services.AddSingleton<IAgentMemoryStore>(sp => new RedisAgentMemoryStore(
            sp.GetRequiredService<IConnectionMultiplexer>(), entryTtl, keyPrefix));
        return builder;
    }

    // Keyed factories bind each store to its requested configuration and let DI dispose owned connections.
    // They never silently reuse an unrelated connection registered by the application.
    private static object RegisterOwnedConnection(IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var key = new OwnedConnectionKey(connectionString);
        if (!services.Any(d => d.IsKeyedService && Equals(d.ServiceKey, key)))
            services.AddKeyedSingleton<IConnectionMultiplexer>(key, (_, _) => ConnectionMultiplexer.Connect(connectionString));
        return key;
    }

    private sealed record OwnedConnectionKey(string ConnectionString);

}