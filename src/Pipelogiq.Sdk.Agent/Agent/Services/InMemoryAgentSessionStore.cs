using System.Collections.Concurrent;

using PipelogiqSDK.Agent.Models;

namespace PipelogiqSDK.Agent.Services;

/// <summary>
/// In-process session store with automatic TTL expiry.
/// Suitable for single-instance deployments and testing.
/// For multi-instance deployments replace with Redis / Postgres.
/// </summary>
public sealed class InMemoryAgentSessionStore : IAgentSessionStore
{
    /// <summary>How long a session survives after its last save (loads do not refresh TTL). Default: 2 hours.</summary>
    public TimeSpan SessionTtl { get; init; } = TimeSpan.FromHours(2);

    private readonly ConcurrentDictionary<string, Entry> _sessions = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<List<AgentConversationTurn>?> LoadAsync(string sessionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_sessions.TryGetValue(sessionId, out var entry))
        {
            if (DateTimeOffset.UtcNow - entry.SavedAt < SessionTtl)
                return Task.FromResult<List<AgentConversationTurn>?>(Clone(entry.History));

            _sessions.TryRemove(sessionId, out _);
        }

        return Task.FromResult<List<AgentConversationTurn>?>(null);
    }

    /// <inheritdoc />
    public Task SaveAsync(string sessionId, List<AgentConversationTurn> history, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _sessions[sessionId] = new Entry(Clone(history), DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ClearAsync(string sessionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _sessions.TryRemove(sessionId, out _);
        return Task.CompletedTask;
    }

    private static List<AgentConversationTurn> Clone(IEnumerable<AgentConversationTurn> history) => history.Select(t => new AgentConversationTurn { Type = t.Type, ToolName = t.ToolName, Content = t.Content, Approved = t.Approved }).ToList();

    private sealed record Entry(List<AgentConversationTurn> History, DateTimeOffset SavedAt);
}