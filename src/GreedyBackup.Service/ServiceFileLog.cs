using GreedyBackup.Core;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace GreedyBackup.Service;

/// <summary>
/// Rotating daily file log with a controlled lifetime. Serilog's file sink keeps the current
/// file open, so it cannot be deleted while the service is running. This delegating sink owns
/// an inner file logger: clearing disposes it, deletes all service-*.log files and creates a
/// fresh logger for subsequent events.
/// </summary>
public sealed class ServiceFileLog : ILogEventSink, IDisposable
{
    private readonly object _sync = new();
    private readonly string _path;
    private Logger? _inner;
    private bool _disposed;

    public ServiceFileLog(string? path = null)
    {
        _path = path ?? Path.Combine(AppPaths.LogsDirectory, "service-.log");
    }

    public void Emit(LogEvent logEvent)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
            _inner ??= CreateInnerLogger();
            _inner.Write(logEvent);
        }
    }

    /// <summary>Deletes all current and rolled service log files after closing the active file.</summary>
    public void Clear()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _inner?.Dispose();
            _inner = null;
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            {
                var pattern = Path.GetFileNameWithoutExtension(_path) + "*.log";
                foreach (var file in Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly))
                {
                    File.Delete(file);
                }
            }
            // The logger is recreated lazily on the next event so the directory stays clean after Clear.
        }
    }

    private Logger CreateInnerLogger()
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.File(
                _path,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true)
            .CreateLogger();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _inner?.Dispose();
            _inner = null;
        }
    }
}
