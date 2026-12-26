using System.Collections.Concurrent;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Service;

/// <summary>Thread-safe registry of per-job runtime status (state, progress, last error, next run).</summary>
public sealed class JobStatusRegistry
{
    private readonly ConcurrentDictionary<string, JobStatusDto> _statuses = new(StringComparer.OrdinalIgnoreCase);

    public JobStatusDto Get(string jobId)
    {
        return _statuses.TryGetValue(jobId, out var status)
            ? Clone(status)
            : new JobStatusDto { JobId = jobId, State = JobRunState.Idle };
    }

    public IReadOnlyList<JobStatusDto> GetAll() => _statuses.Values.Select(Clone).ToList();

    public void Update(string jobId, Action<JobStatusDto> change)
    {
        var status = _statuses.GetOrAdd(jobId, id => new JobStatusDto { JobId = id, State = JobRunState.Idle });
        lock (status)
        {
            change(status);
        }
    }

    public void SetState(string jobId, JobRunState state)
        => Update(jobId, s =>
        {
            s.State = state;
            if (state == JobRunState.Running)
            {
                s.ProgressPercent = 0;
                s.BytesPerSecond = 0;
                s.CurrentStage = null;
                s.LastError = null;
                s.LastRunUtc = DateTimeOffset.UtcNow;
            }
        });

    public void SetStage(string jobId, string stage)
        => Update(jobId, s => s.CurrentStage = stage);

    public void SetProgress(string jobId, double percent)
        => Update(jobId, s => s.ProgressPercent = Math.Clamp(percent, 0, 100));

    public void SetNextRun(string jobId, DateTimeOffset? nextRunUtc)
        => Update(jobId, s => s.NextRunUtc = nextRunUtc);

    public void SetError(string jobId, string? error)
        => Update(jobId, s => s.LastError = error);

    public void Remove(string jobId) => _statuses.TryRemove(jobId, out _);

    private static JobStatusDto Clone(JobStatusDto source)
    {
        lock (source)
        {
            return new JobStatusDto
            {
                JobId = source.JobId,
                State = source.State,
                LastRunUtc = source.LastRunUtc,
                NextRunUtc = source.NextRunUtc,
                ProgressPercent = source.ProgressPercent,
                BytesPerSecond = source.BytesPerSecond,
                CurrentStage = source.CurrentStage,
                LastError = source.LastError,
            };
        }
    }
}
