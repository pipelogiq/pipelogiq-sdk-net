using Microsoft.Extensions.Logging;

using PipelogiqSDK.Contracts;

namespace PipelogiqSDK.StageHelper;

/// <summary>Thread-safe stage log collector.</summary>
public class PipelineLogger
{
    private readonly object _sync = new();
    private readonly List<StageLogDto> _logs = new();

    /// <summary>Returns a snapshot. Use Info, Warning, Error or AddRange to add entries.</summary>
    public List<StageLogDto> Logs
    {
        get { lock (_sync) return _logs.ToList(); }
    }

    /// <summary>Appends log entries returned explicitly by a handler.</summary>
    public void AddRange(IEnumerable<StageLogDto> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var snapshot = entries.Where(entry => entry is not null).ToList();
        lock (_sync) _logs.AddRange(snapshot);
    }

    /// <summary>Adds an information entry.</summary>
    public void Info(string message) => Log(message, LogLevel.Information);
    /// <summary>Adds a warning entry.</summary>
    public void Warning(string message) => Log(message, LogLevel.Warning);
    /// <summary>Adds an error entry.</summary>
    public void Error(string message) => Log(message, LogLevel.Error);

    private void Log(string message, LogLevel level)
    {
        var entry = new StageLogDto { Created = DateTime.UtcNow, Message = message, LogLevel = level.ToString() };
        lock (_sync) _logs.Add(entry);
    }
}