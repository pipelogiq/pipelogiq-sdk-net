using System.Text.Json;

using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Agent.Services;

using StackExchange.Redis;

namespace PipelogiqSDK.Redis;

/// <summary>
/// Redis-backed conversation session store.
/// Shared across instances; concurrent saves use last-write-wins whole-history replacement.
/// Each session is stored as a JSON string under key "pipelogiq:session:{sessionId}"
/// with automatic TTL expiry.
/// </summary>
public sealed class RedisAgentSessionStore : IAgentSessionStore
{
    private readonly IDatabase _db;
    private readonly string _keyPrefix;
    private readonly TimeSpan _ttl;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <param name="redis">Connected Redis multiplexer.</param>
    /// <param name="sessionTtl">How long a session survives after its last save (loads do not refresh TTL). Default: 2 hours.</param>
    /// <param name="keyPrefix">Optional application/tenant namespace. Use consistently on all workers; changing it selects different stored data.</param>
    public RedisAgentSessionStore(IConnectionMultiplexer redis, TimeSpan? sessionTtl = null, string keyPrefix = "pipelogiq")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyPrefix);
        _keyPrefix = keyPrefix;
        _db = redis.GetDatabase();
        _ttl = sessionTtl ?? TimeSpan.FromHours(2);
        if (_ttl <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(sessionTtl));
    }

    /// <inheritdoc />
    public async Task<List<AgentConversationTurn>?> LoadAsync(string sessionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var json = await _db.StringGetAsync(BuildKey(sessionId)).WaitAsync(ct);
        if (json.IsNullOrEmpty) return null;

        return JsonSerializer.Deserialize<List<AgentConversationTurn>>(json!, JsonOptions);
    }

    /// <inheritdoc />
    public async Task SaveAsync(string sessionId, List<AgentConversationTurn> history, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var json = JsonSerializer.Serialize(history, JsonOptions);
        await _db.StringSetAsync(BuildKey(sessionId), json, _ttl).WaitAsync(ct);
    }

    /// <inheritdoc />
    public async Task ClearAsync(string sessionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await _db.KeyDeleteAsync(BuildKey(sessionId)).WaitAsync(ct);
    }

    private string BuildKey(string sessionId) => $"{_keyPrefix}:session:{sessionId}";
}