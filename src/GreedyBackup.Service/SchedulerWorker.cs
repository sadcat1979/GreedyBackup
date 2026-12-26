using ILogger = Serilog.ILogger;
using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Data;
using GreedyBackup.Core.Snapshots;
using Serilog;

namespace GreedyBackup.Service;

/// <summary>
/// Background scheduler: runs jobs by schedule (Daily, Weekly, AtStartup, OnDriveConnected),
/// performs catch-up of missed runs, recovers jobs interrupted by a service crash and
/// cleans orphaned VSS snapshot sets on startup.
/// </summary>
public sealed class SchedulerWorker : BackgroundService
{
    private readonly JobRepository _jobs;
    private readonly BackupPointRepository _points;
    private readonly JobExecutor _executor;
    private readonly JobStatusRegistry _statuses;
    private readonly SnapshotOrphanCleaner _orphanCleaner;
    private readonly ILogger _log = Log.ForContext<SchedulerWorker>();

    private readonly HashSet<string> _startupTriggered = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _drivesPresent = new(StringComparer.OrdinalIgnoreCase);

    public SchedulerWorker(
        Database db,
        JobExecutor executor,
        JobStatusRegistry statuses,
        SnapshotOrphanCleaner orphanCleaner)
    {
        _jobs = new JobRepository(db);
        _points = new BackupPointRepository(db);
        _executor = executor;
        _statuses = statuses;
        _orphanCleaner = orphanCleaner;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            StartupRecovery();
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Startup recovery failed.");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Scheduler tick failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Clean orphaned snapshots and restart jobs interrupted by the previous shutdown.</summary>
    private void StartupRecovery()
    {
        try
        {
            var cleaned = _orphanCleaner.Cleanup();
            if (cleaned > 0)
            {
                _log.Information("Cleaned {Count} orphaned snapshot set(s).", cleaned);
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Snapshot orphan cleanup failed.");
        }

        foreach (var point in _points.GetRunning())
        {
            point.Status = "Cancelled";
            point.CompletedUtc = DateTimeOffset.UtcNow;
            point.Error = "Interrupted by service restart.";
            _points.Upsert(point);
            _log.Warning("Backup point {PointId} of job {JobId} was interrupted; the job will be restarted.", point.Id, point.JobId);

            var job = _jobs.Get(point.JobId);
            if (job is { Enabled: true } && !_executor.IsRunning(job.Id))
            {
                try
                {
                    _executor.Start(job.Id, "recovery");
                }
                catch (Exception ex)
                {
                    _log.Warning(ex, "Could not restart job {JobId}.", job.Id);
                }
            }
        }
    }

    private void Tick()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var job in _jobs.GetAll())
        {
            if (!job.Enabled)
            {
                _statuses.SetNextRun(job.Id, null);
                continue;
            }

            if (_executor.IsRunning(job.Id))
            {
                continue;
            }

            if (IsDue(job, now))
            {
                _log.Information("Scheduling job '{Name}' ({Id}) by {Kind}.", job.Name, job.Id, job.Schedule.Kind);
                try
                {
                    _executor.Start(job.Id, "schedule");
                }
                catch (Exception ex)
                {
                    _log.Warning(ex, "Could not start job {JobId}.", job.Id);
                }
            }

            _statuses.SetNextRun(job.Id, ComputeNextRun(job, now));
        }
    }

    private bool IsDue(JobDto job, DateTimeOffset now)
    {
        switch (job.Schedule.Kind)
        {
            case ScheduleKind.AtStartup:
                return _startupTriggered.Add(job.Id);

            case ScheduleKind.OnDriveConnected:
            {
                var root = job.Schedule.DriveRoot;
                if (string.IsNullOrWhiteSpace(root))
                {
                    return false;
                }
                var present = Directory.Exists(root);
                var wasPresent = _drivesPresent.Contains(job.Id);
                if (present && !wasPresent)
                {
                    _drivesPresent.Add(job.Id);
                    return true;
                }
                if (!present)
                {
                    _drivesPresent.Remove(job.Id);
                }
                return false;
            }

            case ScheduleKind.Daily:
            case ScheduleKind.Weekly:
            {
                var lastRun = _statuses.Get(job.Id).LastRunUtc;
                var reference = lastRun ?? job.CreatedUtc ?? now;
                var next = NextAfter(job.Schedule, reference);
                return next is not null && next <= now;
            }

            default:
                return false;
        }
    }

    private static DateTimeOffset? ComputeNextRun(JobDto job, DateTimeOffset now)
    {
        return job.Schedule.Kind switch
        {
            ScheduleKind.Daily or ScheduleKind.Weekly => NextAfter(job.Schedule, now),
            _ => null,
        };
    }

    /// <summary>First scheduled occurrence strictly after the reference moment (local time).</summary>
    public static DateTimeOffset? NextAfter(ScheduleDto schedule, DateTimeOffset reference)
    {
        var local = reference.ToLocalTime().DateTime;

        switch (schedule.Kind)
        {
            case ScheduleKind.Daily:
            {
                var candidate = local.Date + schedule.Time.ToTimeSpan();
                if (candidate <= local)
                {
                    candidate = candidate.AddDays(1);
                }
                return new DateTimeOffset(candidate);
            }

            case ScheduleKind.Weekly:
            {
                var days = schedule.Days.Count > 0
                    ? schedule.Days
                    : new List<DayOfWeek> { DayOfWeek.Monday };
                for (var offset = 0; offset <= 7; offset++)
                {
                    var date = local.Date.AddDays(offset);
                    if (!days.Contains(date.DayOfWeek))
                    {
                        continue;
                    }
                    var candidate = date + schedule.Time.ToTimeSpan();
                    if (candidate > local)
                    {
                        return new DateTimeOffset(candidate);
                    }
                }
                return null;
            }

            default:
                return null;
        }
    }
}

