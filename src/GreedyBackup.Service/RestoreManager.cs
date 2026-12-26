using System.Collections.Concurrent;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Restore;
using Serilog;

namespace GreedyBackup.Service;

/// <summary>Runs restore operations in the background and exposes their progress per job.</summary>
public sealed class RestoreManager
{
    private readonly RestoreEngine _engine;
    private readonly ConcurrentDictionary<string, RestoreProgressDto> _progress = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task> _running = new(StringComparer.OrdinalIgnoreCase);

    public RestoreManager(RestoreEngine engine) => _engine = engine;

    public void Start(RestoreRequestDto request)
    {
        if (request is null)
        {
            throw new ServiceException("Restore request is missing.");
        }
        if (string.IsNullOrWhiteSpace(request.JobId))
        {
            throw new ServiceException("Job id is required.");
        }
        if (string.IsNullOrWhiteSpace(request.BackupPointId))
        {
            throw new ServiceException("Backup point id is required.");
        }
        if (!request.RestoreToOriginalLocation && string.IsNullOrWhiteSpace(request.TargetDirectory))
        {
            throw new ServiceException("Target directory is required.");
        }
        if (_running.ContainsKey(request.JobId))
        {
            throw new ServiceException("A restore is already running for this job.");
        }

        _progress[request.JobId] = new RestoreProgressDto
        {
            JobId = request.JobId,
            Stage = "Preparing",
            IsRunning = true,
        };

        // Registered before the task starts, so a second Start() always sees it.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _running[request.JobId] = completion.Task;

        _ = Task.Run(async () =>
        {
            try
            {
                var outcome = await _engine.RestoreAsync(request, p => Apply(request.JobId, p)).ConfigureAwait(false);
                Update(request.JobId, p =>
                {
                    p.IsRunning = false;
                    p.Completed = true;
                    p.ProgressPercent = 100;
                    p.Stage = "Done";
                    p.CurrentFile = null;
                    p.TotalFiles = outcome.TotalFiles;
                    p.RestoredFiles = outcome.RestoredFiles;
                    p.SkippedFiles = outcome.SkippedFiles;
                    p.Warnings = outcome.Warnings.ToList();
                    p.Error = null;
                });
                Log.Information(
                    "Restore of point {PointId} finished: {Restored} restored, {Skipped} skipped, {Warnings} warning(s).",
                    request.BackupPointId, outcome.RestoredFiles, outcome.SkippedFiles, outcome.Warnings.Count);
            }
            catch (Exception ex)
            {
                Update(request.JobId, p =>
                {
                    p.IsRunning = false;
                    p.Completed = true;
                    p.Error = ex.Message;
                });
                Log.Error(ex, "Restore of point {PointId} failed.", request.BackupPointId);
            }
            finally
            {
                _running.TryRemove(request.JobId, out _);
                completion.TrySetResult();
            }
        });
    }

    public RestoreProgressDto GetProgress(string jobId)
    {
        if (_progress.TryGetValue(jobId, out var progress))
        {
            lock (progress)
            {
                return Clone(progress);
            }
        }
        return new RestoreProgressDto { JobId = jobId };
    }

    public Task WaitAsync(string jobId)
        => _running.TryGetValue(jobId, out var task) ? task : Task.CompletedTask;

    /// <summary>File state of a backup point (used by the GUI to show what can be restored).</summary>
    public GreedyBackup.Core.Increments.ManifestState GetState(string jobId, string backupPointId)
        => _engine.GetState(jobId, backupPointId);

    private void Apply(string jobId, RestoreProgressDto update)
    {
        Update(jobId, p =>
        {
            p.Stage = update.Stage;
            p.CurrentFile = update.CurrentFile;
            p.ProgressPercent = update.ProgressPercent;
            p.TotalFiles = update.TotalFiles;
            p.RestoredFiles = update.RestoredFiles;
            p.SkippedFiles = update.SkippedFiles;
        });
    }

    private void Update(string jobId, Action<RestoreProgressDto> change)
    {
        var progress = _progress.GetOrAdd(jobId, id => new RestoreProgressDto { JobId = id });
        lock (progress)
        {
            change(progress);
        }
    }

    private static RestoreProgressDto Clone(RestoreProgressDto source) => new()
    {
        JobId = source.JobId,
        ProgressPercent = source.ProgressPercent,
        Stage = source.Stage,
        CurrentFile = source.CurrentFile,
        TotalFiles = source.TotalFiles,
        RestoredFiles = source.RestoredFiles,
        SkippedFiles = source.SkippedFiles,
        IsRunning = source.IsRunning,
        Completed = source.Completed,
        Error = source.Error,
        Warnings = source.Warnings.ToList(),
    };
}
