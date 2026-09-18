using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PipelogiqSDK.Agent.Extensions;
using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Agent.Services;
using PipelogiqSDK.Redis;
using PipelogiqSDK.Postgres;
using StackExchange.Redis;
using Xunit;

namespace PipelogiqSDK.Tests.Agent;

public sealed class AgentStoreHardeningTests
{
    [Fact]
    public async Task InMemorySessionStore_DefensivelyCopiesBothSaveAndLoad()
    {
        var store = new InMemoryAgentSessionStore();
        var history = History();
        await store.SaveAsync("s", history);
        history[0].Content = "changed";
        history.Clear();
        var loaded = (await store.LoadAsync("s"))!;
        Assert.Equal("original", Assert.Single(loaded).Content);
        loaded[0].Content = "also changed";
        Assert.Equal("original", Assert.Single((await store.LoadAsync("s"))!).Content);
        await store.ClearAsync("s");
        Assert.Null(await store.LoadAsync("s"));
    }

    [Fact]
    public async Task InMemoryMemoryStore_DoesNotLeakMutableEntriesOrRecallScores()
    {
        var store = new InMemoryAgentMemoryStore();
        var entry = new AgentMemoryEntry { SessionId = "s", Content = "apple banana" };
        await store.StoreAsync(entry);
        entry.Content = "changed";
        var recalled = Assert.Single(await store.RecallAsync("s", "apple"));
        Assert.Equal(1, recalled.RelevanceScore);
        recalled.Content = "changed twice";
        recalled.RelevanceScore = 99;
        var next = Assert.Single(await store.RecallAsync("s", "pear"));
        Assert.Equal("apple banana", next.Content);
        Assert.Equal(0, next.RelevanceScore);
        Assert.Equal(99, recalled.RelevanceScore);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.RecallAsync("s", "q", ct: new CancellationToken(true)));
    }

    [Fact]
    public void RedisOwnedRegistrationIsLazy_AndDoesNotReplaceApplicationConnection()
    {
        var services = new ServiceCollection();
        var builder = services.AddPipelogiqAgent(o => o.LlmApiKey = "fixture");
        builder.UseRedisStores(services, "not-a-real-redis.invalid:1,connectTimeout=1,abortConnect=true");
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IConnectionMultiplexer) && !d.IsKeyedService);
        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(IConnectionMultiplexer) && d.IsKeyedService);
        Assert.NotNull(descriptor.KeyedImplementationFactory);
        using var provider = services.BuildServiceProvider(); // No connection attempt during registration/build.
    }

    [RedisFact, Trait("Category", "Integration")]
    public async Task Redis_RoundtripsNamespacesTTLAndCancellation()
    {
        using var redis = await ConnectionMultiplexer.ConnectAsync(Environment.GetEnvironmentVariable("PIPELOGIQ_TEST_REDIS")!);
        var prefix = "audit:" + Guid.NewGuid().ToString("N");
        var sessions = new RedisAgentSessionStore(redis, TimeSpan.FromHours(1), prefix);
        var other = new RedisAgentSessionStore(redis, keyPrefix: prefix + ":other");
        var memory = new RedisAgentMemoryStore(redis, TimeSpan.FromMinutes(5), prefix);
        try
        {
            await sessions.SaveAsync("same", History());
            Assert.Equal("original", Assert.Single((await sessions.LoadAsync("same"))!).Content);
            Assert.Null(await other.LoadAsync("same"));
            var key = prefix + ":session:same";
            var db = redis.GetDatabase();
            Assert.InRange((await db.KeyTimeToLiveAsync(key))!.Value.TotalSeconds, 3500, 3600);
            await db.KeyExpireAsync(key, TimeSpan.FromSeconds(30));
            Assert.NotNull(await sessions.LoadAsync("same"));
            Assert.InRange((await db.KeyTimeToLiveAsync(key))!.Value.TotalSeconds, 0, 30); // Load does not refresh.
            await memory.StoreAsync(new AgentMemoryEntry { SessionId = "same", Content = "needle" });
            Assert.Equal("needle", Assert.Single(await memory.RecallAsync("same", "needle")).Content);
            Assert.InRange((await db.KeyTimeToLiveAsync(prefix + ":memory:same"))!.Value.TotalSeconds, 290, 300);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sessions.SaveAsync("cancelled", History(), new CancellationToken(true)));
            Assert.False(await db.KeyExistsAsync(prefix + ":session:cancelled"));
            await db.KeyExpireAsync(key, TimeSpan.Zero);
            Assert.Null(await sessions.LoadAsync("same"));
        }
        finally { await sessions.ClearAsync("same"); await memory.ClearSessionAsync("same"); }
    }

    [RedisFact, Trait("Category", "Integration")]
    public async Task RedisOwnedFactoryHonorsExplicitConnection_AndDisposesOnlyOwnedMultiplexer()
    {
        var connection = Environment.GetEnvironmentVariable("PIPELOGIQ_TEST_REDIS")!;
        using var external = await ConnectionMultiplexer.ConnectAsync(connection + ",defaultDatabase=1");
        var services = new ServiceCollection();
        services.AddSingleton<IConnectionMultiplexer>(external);
        var prefix = "audit:" + Guid.NewGuid().ToString("N");
        var builder = services.AddPipelogiqAgent(o => o.LlmApiKey = "fixture");
        builder.UseRedisStores(services, connection + ",defaultDatabase=0", keyPrefix: prefix);
        var descriptor = Assert.Single(services, d => d.IsKeyedService && d.ServiceType == typeof(IConnectionMultiplexer));
        IConnectionMultiplexer owned;
        using (var provider = services.BuildServiceProvider())
        {
            owned = provider.GetRequiredKeyedService<IConnectionMultiplexer>(descriptor.ServiceKey);
            await provider.GetRequiredService<IAgentSessionStore>().SaveAsync("s", History());
            Assert.True(await owned.GetDatabase().KeyExistsAsync(prefix + ":session:s"));
            Assert.False(await external.GetDatabase().KeyExistsAsync(prefix + ":session:s"));
            await provider.GetRequiredService<IAgentSessionStore>().ClearAsync("s");
        }
        Assert.False(owned.IsConnected);
        Assert.True(external.IsConnected);
    }

    [PostgresFact, Trait("Category", "Integration")]
    public async Task Postgres_RoundtripsNamespacesExpirationCleanupMemoryAndCancellation()
    {
        var connection = Environment.GetEnvironmentVariable("PIPELOGIQ_TEST_POSTGRES")!;
        var prefix = "audit:" + Guid.NewGuid().ToString("N");
        var sessions = new PostgresAgentSessionStore(connection, TimeSpan.FromHours(1), prefix);
        var other = new PostgresAgentSessionStore(connection, keyPrefix: prefix + ":other");
        var memory = new PostgresAgentMemoryStore(connection, prefix);
        var otherMemory = new PostgresAgentMemoryStore(connection, prefix + ":other");
        await sessions.EnsureSchemaAsync(); await memory.EnsureSchemaAsync();
        try
        {
            await sessions.SaveAsync("same", History()); await other.SaveAsync("same", History());
            var load = (await sessions.LoadAsync("same"))!;
            Assert.Equal("original", Assert.Single(load).Content);
            load[0].Content = "local mutation";
            Assert.Equal("original", Assert.Single((await sessions.LoadAsync("same"))!).Content);
            await memory.StoreAsync(new AgentMemoryEntry { Id = "same-id", SessionId = "same", Content = "needle" });
            await otherMemory.StoreAsync(new AgentMemoryEntry { Id = "same-id", SessionId = "same", Content = "other" });
            var recalled = Assert.Single(await memory.RecallAsync("same", "needle"));
            Assert.Equal("same-id", recalled.Id); Assert.Equal("same", recalled.SessionId); Assert.Equal("needle", recalled.Content);
            Assert.Equal("other", Assert.Single(await otherMemory.RecallAsync("same", "other")).Content);
            await using var db = new NpgsqlConnection(connection); await db.OpenAsync();
            await using var command = db.CreateCommand();
            command.CommandText = "UPDATE pipelogiq_sessions SET expires_at = now() - interval '1 second' WHERE session_id = @key";
            command.Parameters.AddWithValue("key", $"{prefix.Length}:{prefix}:same"); await command.ExecuteNonQueryAsync();
            Assert.Null(await sessions.LoadAsync("same")); Assert.NotNull(await other.LoadAsync("same"));
            Assert.Equal(1, await sessions.DeleteExpiredAsync()); Assert.Equal(0, await sessions.DeleteExpiredAsync());
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sessions.SaveAsync("cancelled", History(), new CancellationToken(true)));
        }
        finally { await sessions.ClearAsync("same"); await other.ClearAsync("same"); await memory.ClearSessionAsync("same"); await otherMemory.ClearSessionAsync("same"); }
    }

    private static List<AgentConversationTurn> History() => [new() { Type = "user_message", Content = "original" }];
}

public sealed class RedisFactAttribute : FactAttribute
{
    public RedisFactAttribute() { if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PIPELOGIQ_TEST_REDIS"))) Skip = "Set PIPELOGIQ_TEST_REDIS to an isolated Redis test instance."; }
}
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute() { if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PIPELOGIQ_TEST_POSTGRES"))) Skip = "Set PIPELOGIQ_TEST_POSTGRES to an isolated PostgreSQL test database."; }
}