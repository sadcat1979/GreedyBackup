using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Archivers;
using GreedyBackup.Core.Data;
using GreedyBackup.Core.Security;
using GreedyBackup.Core.Storage;
using Serilog;

namespace GreedyBackup.Service;

/// <summary>Implementation of the service RPC surface.</summary>
public sealed class BackupServiceApi : IBackupServiceApi
{
    private readonly JobRepository _jobs;
    private readonly BackupPointRepository _points;
    private readonly SecretStore _secrets;
    private readonly StorageProviderFactory _storageFactory;
    private readonly JobStatusRegistry _statuses;
    private readonly JobExecutor _executor;
    private readonly LogBuffer _logs;
    private readonly IArchiver _archiver;
    private readonly string _sevenZipPath;

    public BackupServiceApi(
        Database db,
        SecretStore secrets,
        StorageProviderFactory storageFactory,
        JobStatusRegistry statuses,
        JobExecutor executor,
        LogBuffer logs,
        IArchiver archiver,
        string sevenZipPath)
    {
        _jobs = new JobRepository(db);
        _points = new BackupPointRepository(db);
        _secrets = secrets;
        _storageFactory = storageFactory;
        _statuses = statuses;
        _executor = executor;
        _logs = logs;
        _archiver = archiver;
        _sevenZipPath = sevenZipPath;
    }

    public Task<IReadOnlyList<JobDto>> GetJobsAsync(CancellationToken ct = default)
        => Task.FromResult(_jobs.GetAll());

    public Task<JobDto> SaveJobAsync(JobDto job, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(job.Name))
        {
            throw new ServiceException("Job name is required.");
        }
        if (string.IsNullOrWhiteSpace(job.Id))
        {
            job.Id = Guid.NewGuid().ToString("N");
        }

        var existing = _jobs.Get(job.Id);
        job.CreatedUtc = existing?.CreatedUtc ?? DateTimeOffset.UtcNow;
        job.UpdatedUtc = DateTimeOffset.UtcNow;
        job.HasArchivePassword = _secrets.Has(StorageProviderFactory.ArchivePasswordSecretName(job.Id));

        _jobs.Upsert(job);
        Log.Information("Job '{Name}' ({Id}) saved.", job.Name, job.Id);
        return Task.FromResult(job);
    }

    public Task DeleteJobAsync(string jobId, CancellationToken ct = default)
    {
        _executor.Cancel(jobId);
        _jobs.Delete(jobId);
        _statuses.Remove(jobId);
        Log.Information("Job {JobId} deleted.", jobId);
        return Task.CompletedTask;
    }

    public Task StartJobAsync(string jobId, CancellationToken ct = default)
    {
        if (_jobs.Get(jobId) is null)
        {
            throw new ServiceException($"Job '{jobId}' was not found.");
        }
        _executor.Start(jobId, "manual");
        return Task.CompletedTask;
    }

    public Task CancelJobAsync(string jobId, CancellationToken ct = default)
    {
        if (!_executor.Cancel(jobId))
        {
            throw new ServiceException($"Job '{jobId}' is not running.");
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<JobStatusDto>> GetStatusesAsync(CancellationToken ct = default)
    {
        var known = _statuses.GetAll().ToDictionary(s => s.JobId, StringComparer.OrdinalIgnoreCase);
        var result = new List<JobStatusDto>();
        foreach (var job in _jobs.GetAll())
        {
            result.Add(known.TryGetValue(job.Id, out var status)
                ? status
                : new JobStatusDto { JobId = job.Id, State = JobRunState.Idle });
        }
        return Task.FromResult<IReadOnlyList<JobStatusDto>>(result);
    }

    public Task<JobStatusDto> GetJobStatusAsync(string jobId, CancellationToken ct = default)
        => Task.FromResult(_statuses.Get(jobId));

    public Task<IReadOnlyList<BackupPointDto>> GetBackupPointsAsync(string jobId, CancellationToken ct = default)
        => Task.FromResult(_points.GetByJob(jobId));

    public Task<IReadOnlyList<ManifestEntryDto>> GetManifestAsync(string backupPointId, CancellationToken ct = default)
        => Task.FromResult(_points.GetManifest(backupPointId));

    public async Task VerifyArchiveAsync(string backupPointId, CancellationToken ct = default)
    {
        var point = _points.Get(backupPointId) ?? throw new ServiceException($"Backup point '{backupPointId}' was not found.");
        var job = _jobs.Get(point.JobId) ?? throw new ServiceException($"Job '{point.JobId}' was not found.");
        if (string.IsNullOrEmpty(point.ArchiveKey))
        {
            throw new ServiceException("This backup point has no archive to verify.");
        }

        var target = job.Targets.FirstOrDefault(t => t.Kind == StorageKind.LocalFolder)
                     ?? throw new ServiceException("Archive verification is currently supported for local folder targets only.");

        using var storage = _storageFactory.Create(job, target);
        var local = (LocalFolderStorageProvider)storage;
        var archivePath = Path.Combine(local.Root, point.ArchiveKey.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(archivePath))
        {
            throw new ServiceException($"Archive not found: {archivePath}");
        }

        var password = _storageFactory.GetArchivePassword(job.Id);
        var result = await _archiver.TestAsync(archivePath, password, _sevenZipPath, ct).ConfigureAwait(false);
        if (!result.Success)
        {
            throw new ServiceException($"Archive verification failed: {result.Message}");
        }
        Log.Information("Archive of point {PointId} verified successfully.", backupPointId);
    }

    public Task<IReadOnlyList<LogEntryDto>> GetLogsAsync(int skip, int take, string? level, string? jobId, CancellationToken ct = default)
        => Task.FromResult(_logs.Query(skip, take, level, jobId));

    public async Task<TestConnectionResultDto> TestStorageAsync(StorageTargetDto target, CancellationToken ct = default)
    {
        try
        {
            using var provider = _storageFactory.Create(new JobDto(), target);
            var result = await provider.TestConnectionAsync(ct).ConfigureAwait(false);
            return new TestConnectionResultDto
            {
                Success = result.Success,
                Message = result.Message,
                LatencyMs = result.LatencyMs,
            };
        }
        catch (Exception ex)
        {
            return new TestConnectionResultDto { Success = false, Message = ex.Message };
        }
    }

    public Task StartRestoreAsync(RestoreRequestDto request, CancellationToken ct = default)
        => throw new ServiceException("Restore is not implemented yet (planned for stage 6).");

    public Task<RestoreProgressDto> GetRestoreProgressAsync(string jobId, CancellationToken ct = default)
        => Task.FromResult(new RestoreProgressDto { JobId = jobId });

    public Task SetArchivePasswordAsync(string jobId, string? password, CancellationToken ct = default)
    {
        var name = StorageProviderFactory.ArchivePasswordSecretName(jobId);
        if (string.IsNullOrEmpty(password))
        {
            _secrets.Remove(name);
        }
        else
        {
            _secrets.Set(name, password);
        }

        if (_jobs.Get(jobId) is { } job)
        {
            job.HasArchivePassword = !string.IsNullOrEmpty(password);
            _jobs.Upsert(job);
        }
        return Task.CompletedTask;
    }

    public Task SetStoragePasswordAsync(string jobId, string targetId, string? password, CancellationToken ct = default)
    {
        var job = _jobs.Get(jobId) ?? throw new ServiceException($"Job '{jobId}' was not found.");
        var target = job.Targets.FirstOrDefault(t => t.Id == targetId)
                     ?? throw new ServiceException($"Storage target '{targetId}' was not found.");
        var name = StorageProviderFactory.PasswordSecretName(job, target);
        if (string.IsNullOrEmpty(password))
        {
            _secrets.Remove(name);
        }
        else
        {
            _secrets.Set(name, password);
        }
        return Task.CompletedTask;
    }
}
