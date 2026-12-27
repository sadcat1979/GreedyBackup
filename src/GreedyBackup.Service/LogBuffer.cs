using System.Collections.Concurrent;
using GreedyBackup.Contracts.Dto;
using Serilog.Core;
using Serilog.Events;

namespace GreedyBackup.Service;

/// <summary>
/// In-memory ring buffer of recent log records, exposed to the GUI via GetLogs
/// and also wired into Serilog so that every log line lands here.
/// </summary>
public sealed class LogBuffer : ILogEventSink
{
    private readonly ConcurrentQueue<LogEntryDto> _entries = new();
    private readonly int _capacity;

    public LogBuffer(int capacity = 5000) => _capacity = capacity;

    public void Emit(LogEvent logEvent)
    {
        var exception = logEvent.Exception?.ToString();
        string? jobId = null;
        if (logEvent.Properties.TryGetValue("JobId", out var value) && value is ScalarValue { Value: not null } scalar)
        {
            jobId = scalar.Value.ToString();
        }

        Add(new LogEntryDto
        {
            TimestampUtc = logEvent.Timestamp.ToUniversalTime(),
            Level = logEvent.Level.ToString(),
            Message = logEvent.RenderMessage(),
            JobId = jobId,
            Exception = exception,
        });
    }

    public void Add(LogEntryDto entry)
    {
        _entries.Enqueue(entry);
        while (_entries.Count > _capacity && _entries.TryDequeue(out _))
        {
            // Trim the oldest entries.
        }
    }

    /// <summary>Removes all buffered entries shown in the client (files on disk are not touched).</summary>
    public void Clear()
    {
        while (_entries.TryDequeue(out _))
        {
            // Drain the queue.
        }
    }

    public IReadOnlyList<LogEntryDto> Query(int skip, int take, string? level, string? jobId)
    {
        var query = _entries.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(level))
        {
            query = query.Where(e => string.Equals(e.Level, level, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(jobId))
        {
            query = query.Where(e => string.Equals(e.JobId, jobId, StringComparison.OrdinalIgnoreCase));
        }

        return query
            .Reverse() // newest first
            .Skip(Math.Max(0, skip))
            .Take(Math.Clamp(take, 0, 1000))
            .ToList();
    }
}
