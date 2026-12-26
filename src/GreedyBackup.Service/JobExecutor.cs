using ILogger = Serilog.ILogger;
using System.Collections.Concurrent;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;
using Serilog;

namespace GreedyBackup.Service;

/// <summary>
/// Starts job runs in the background, limits concurrency, and supports cancellation.
/// </summary>
public sealed class JobExecutor
{
    private sealed class RunHandle
    {
        public required CancellationTokenSource Cts { get; init; }
        public Task Task { get; set; } = Task.CompletedTask;
    }

    private readonly JobRunner _runner;
    private readonly JobStatusRegistry _statuses;
    private readonly ILogger _log;
    private readonly ConcurrentDictionary<string, RunHandle> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _slots;

    public JobExecutor(JobRunner runner, JobStatusRegistry statuses, int maxConcurrency = 2)
    {
        _runner = runner;
        _statuses = statuses;
        _log = Log.ForContext<JobExecutor>();
        _slots = new SemaphoreSlim(Math.Max(1, maxConcurrency));
    }

    public bool IsRunning(string jobId) => _running.ContainsKey(jobId);

    /// <summary>Queues a job run. Throws when the same job is already running or queued.</summary>
    public void Start(string jobId, string trigger)
    {
        var cts = new CancellationTokenSource();
        var handle = new RunHandle { Cts = cts };
        if (!_running.TryAdd(jobId, handle))
        {
            cts.Dispose();
            throw new ServiceException($"Job '{jobId}' is already running.");
        }

        _statuses.SetState(jobId, JobRunState.Queued);
        _statuses.SetStage(jobId, "Queued");

        handle.Task = Task.Run(async () =>
        {
            try
            {
                await _slots.WaitAsync(cts.Token).ConfigureAwait(false);
                try
                {
                    _log.Information("Job {JobId} run triggered by {Trigger}.", jobId, trigger);
                    await _runner.RunAsync(jobId, cts.Token).ConfigureAwait(false);
                }
                finally
                {
                    _slots.Release();
                }
            }
            catch (OperationCanceledException)
            {
                _statuses.SetState(jobId, JobRunState.Cancelled);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Unhandled error while running job {JobId}.", jobId);
                _statuses.SetState(jobId, JobRunState.Failed);
                _statuses.SetError(jobId, ex.Message);
            }
            finally
            {
                _running.TryRemove(jobId, out _);
                cts.Dispose();
            }
        });
    }

    public bool Cancel(string jobId)
    {
        if (!_running.TryGetValue(jobId, out var handle))
        {
            return false;
        }
        handle.Cts.Cancel();
        return true;
    }

    public async Task WaitAsync(string jobId)
    {
        if (_running.TryGetValue(jobId, out var handle))
        {
            await handle.Task.ConfigureAwait(false);
        }
    }

    public async Task WaitAllAsync()
    {
        var tasks = _running.Values.Select(h => h.Task).ToArray();
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch
        {
            // Individual failures are logged inside the run task.
        }
    }

    public void CancelAll()
    {
        foreach (var handle in _running.Values)
        {
            try
            {
                handle.Cts.Cancel();
            }
            catch
            {
                // Ignore.
            }
        }
    }
}

