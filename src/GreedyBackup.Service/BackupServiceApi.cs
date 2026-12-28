using System.Text.Json;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core;
using GreedyBackup.Core.Archivers;
using GreedyBackup.Core.Data;
using GreedyBackup.Core.Security;
using GreedyBackup.Core.Storage;
using Serilog;

namespace GreedyBackup.Service;

/// <summary>Implementation of the service RPC surface.</summary>
public sealed class BackupServiceApi : IBackupServiceApi
{
    private readonly Database _db;
    private readonly JobRepository _jobs;
    private readonly StorageRepository _storages;
    private readonly BackupPointRepository _points;
    private readonly SecretStore _secrets;
    private readonly StorageProviderFactory _storageFactory;
    private readonly JobStatusRegistry _statuses;
    private readonly JobExecutor _executor;
    private readonly LogBuffer _logs;
    private readonly ServiceFileLog? _fileLog;
    private readonly IArchiver _archiver;
    private readonly RestoreManager _restore;
    private readonly string _sevenZipPath;

    public BackupServiceApi(
        Database db,
        SecretStore secrets,
        StorageProviderFactory storageFactory,
        JobStatusRegistry statuses,
        JobExecutor executor,
        LogBuffer logs,
        IArchiver archiver,
        RestoreManager restore,
        string sevenZipPath,
        ServiceFileLog? fileLog = null)
    {
        _db = db;
        _jobs = new JobRepository(db);
        _storages = new StorageRepository(db);
        _points = new BackupPointRepository(db);
        _secrets = secrets;
        _storageFactory = storageFactory;
        _statuses = statuses;
        _executor = executor;
        _logs = logs;
        _fileLog = fileLog;
        _archiver = archiver;
        _restore = restore;
        _sevenZipPath = sevenZipPath;
        _storages.ImportFromJobs();
        MigrateLegacyStorageSecrets();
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
        for (var i = 0; i < job.Targets.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(job.Targets[i].Id))
            {
                job.Targets[i].Id = Guid.NewGuid().ToString("N");
            }

            var stored = _storages.Get(job.Targets[i].Id);
            if (stored is null)
            {
                // Jobs created by older builds (or by API clients) still work: their embedded
                // destinations are imported into the shared list on first save.
                stored = CopyStorage(job.Targets[i]);
                stored.HasPassword = _secrets.Has(StorageProviderFactory.PasswordSecretName(stored));
                _storages.Upsert(stored);
            }

            var selected = CopyStorage(stored);
            selected.HasPassword = _secrets.Has(StorageProviderFactory.PasswordSecretName(selected));
            job.Targets[i] = selected;
        }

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

    public Task<IReadOnlyList<StorageTargetDto>> GetStoragesAsync(CancellationToken ct = default)
    {
        var storages = _storages.GetAll();
        foreach (var storage in storages)
        {
            storage.HasPassword = _secrets.Has(StorageProviderFactory.PasswordSecretName(storage));
        }
        return Task.FromResult<IReadOnlyList<StorageTargetDto>>(storages);
    }

    public Task<StorageTargetDto> SaveStorageAsync(StorageTargetDto storage, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(storage.Name))
        {
            throw new ServiceException("Storage name is required.");
        }
        if (string.IsNullOrWhiteSpace(storage.Location))
        {
            throw new ServiceException("Storage location is required.");
        }
        if (string.IsNullOrWhiteSpace(storage.Id))
        {
            storage.Id = Guid.NewGuid().ToString("N");
        }

        storage.HasPassword = _secrets.Has(StorageProviderFactory.PasswordSecretName(storage));
        _storages.Upsert(storage);

        // Jobs keep their own copy of the destination. Propagate an edit so every job sees the
        // current connection settings and password flag.
        foreach (var job in _jobs.GetAll())
        {
            var changed = false;
            for (var i = 0; i < job.Targets.Count; i++)
            {
                if (!string.Equals(job.Targets[i].Id, storage.Id, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var copy = CopyStorage(storage);
                copy.HasPassword = _secrets.Has(StorageProviderFactory.PasswordSecretName(copy));
                job.Targets[i] = copy;
                changed = true;
            }
            if (changed)
            {
                _jobs.Upsert(job);
            }
        }

        Log.Information("Storage '{Name}' ({Id}) saved.", storage.Name, storage.Id);
        return Task.FromResult(storage);
    }

    public Task DeleteStorageAsync(string storageId, CancellationToken ct = default)
    {
        var storage = _storages.Get(storageId)
                      ?? throw new ServiceException($"Storage '{storageId}' was not found.");
        var users = _jobs.GetAll()
            .Where(j => j.Targets.Any(t => string.Equals(t.Id, storageId, StringComparison.OrdinalIgnoreCase)))
            .Select(j => j.Name)
            .ToList();
        if (users.Count > 0)
        {
            throw new ServiceException(
                $"Storage '{storage.Name}' is used by job(s): {string.Join(", ", users)}. Remove it from those jobs first.");
        }
        if (!_storages.Delete(storageId))
        {
            throw new ServiceException($"Storage '{storageId}' was not found.");
        }
        _secrets.Remove(StorageProviderFactory.PasswordSecretName(storage));
        Log.Information("Storage '{Name}' ({Id}) deleted.", storage.Name, storage.Id);
        return Task.CompletedTask;
    }

    public Task<ServiceSettingsDto> GetSettingsAsync(CancellationToken ct = default)
        => Task.FromResult(CreateSettingsDto());

    public Task<ServiceSettingsDto> SetWorkDirectoryAsync(string? workDirectory, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(workDirectory))
        {
            ServiceSettings.SetWorkDirectory(_db, null);
            Log.Information("Work directory reset to default: {Path}", AppPaths.WorkDirectory);
            return Task.FromResult(CreateSettingsDto());
        }

        string resolved;
        try
        {
            var candidate = Environment.ExpandEnvironmentVariables(workDirectory.Trim());
            if (!Path.IsPathFullyQualified(candidate))
            {
                throw new ServiceException("The temporary folder must be an absolute path.");
            }
            resolved = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            Directory.CreateDirectory(resolved);
            var probe = Path.Combine(resolved, ".greedybackup-write-test-" + Guid.NewGuid().ToString("N"));
            using (File.Create(probe))
            {
                // Create and immediately remove a probe file to confirm the service account can write here.
            }
            File.Delete(probe);
        }
        catch (ServiceException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new ServiceException($"Cannot use temporary folder '{workDirectory}': {ex.Message}");
        }

        ServiceSettings.SetWorkDirectory(_db, resolved);
        Log.Information("Work directory changed to {Path}", resolved);
        return Task.FromResult(CreateSettingsDto());
    }

    private ServiceSettingsDto CreateSettingsDto() => new()
    {
        WorkDirectory = ServiceSettings.GetWorkDirectory(_db),
        DefaultWorkDirectory = AppPaths.WorkDirectory,
    };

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
        if (job.Targets.Count == 0)
        {
            throw new ServiceException("The job has no storage targets.");
        }

        var password = _storageFactory.GetArchivePassword(job.Id);
        Exception? lastError = null;

        foreach (var target in job.Targets)
        {
            try
            {
                using var storage = _storageFactory.Create(job, target);
                if (storage is FileSystemStorageProvider fileSystem)
                {
                    var archivePath = Path.Combine(fileSystem.Root, point.ArchiveKey.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(archivePath))
                    {
                        throw new ServiceException($"Archive not found: {archivePath}");
                    }
                    await VerifyFileAsync(archivePath, password, ct).ConfigureAwait(false);
                }
                else
                {
                    // Remote storage: download the first volume to a temporary file and test it there.
                    var workDirectory = ServiceSettings.GetWorkDirectory(_db);
                    Directory.CreateDirectory(workDirectory);
                    var temp = Path.Combine(workDirectory, $"verify_{point.Id}.7z");
                    try
                    {
                        await storage.DownloadAsync(point.ArchiveKey, temp, null, ct).ConfigureAwait(false);
                        await VerifyFileAsync(temp, password, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        try
                        {
                            if (File.Exists(temp))
                            {
                                File.Delete(temp);
                            }
                        }
                        catch
                        {
                            // Best effort cleanup.
                        }
                    }
                }

                Log.Information("Archive of point {PointId} verified successfully on target '{Target}'.", backupPointId, target.Name);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                Log.Warning(ex, "Verification of point {PointId} failed on target '{Target}'.", backupPointId, target.Name);
            }
        }

        throw new ServiceException($"Archive verification failed on all targets: {lastError?.Message}");
    }

    private async Task VerifyFileAsync(string archivePath, string? password, CancellationToken ct)
    {
        var result = await _archiver.TestAsync(archivePath, password, _sevenZipPath, ct).ConfigureAwait(false);
        if (!result.Success)
        {
            throw new ServiceException($"Archive verification failed: {result.Message}");
        }
    }

    public Task<IReadOnlyList<LogEntryDto>> GetLogsAsync(int skip, int take, string? level, string? jobId, CancellationToken ct = default)
        => Task.FromResult(_logs.Query(skip, take, level, jobId));

    public Task ClearLogsAsync(CancellationToken ct = default)
    {
        // Close and delete the files first; if that fails the client still sees the old UI entries.
        _fileLog?.Clear();
        _logs.Clear();
        return Task.CompletedTask;
    }

    public async Task<TestConnectionResultDto> TestStorageAsync(
        StorageTargetDto target,
        string? storageId = null,
        string? password = null,
        CancellationToken ct = default)
    {
        try
        {
            using var provider = _storageFactory.Create(new JobDto(), target, password);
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

    public Task<IReadOnlyList<ManifestEntryDto>> GetRestoreFilesAsync(string jobId, string backupPointId, CancellationToken ct = default)
    {
        var state = _restore.GetState(jobId, backupPointId);
        IReadOnlyList<ManifestEntryDto> files = state.Entries.Values
            .Where(e => e.EntryType == "File")
            .OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Task.FromResult(files);
    }

    public Task StartRestoreAsync(RestoreRequestDto request, CancellationToken ct = default)
    {
        _restore.Start(request);
        return Task.CompletedTask;
    }

    public Task<RestoreProgressDto> GetRestoreProgressAsync(string jobId, CancellationToken ct = default)
        => Task.FromResult(_restore.GetProgress(jobId));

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

    public Task SetStoragePasswordAsync(string storageId, string? password, CancellationToken ct = default)
    {
        var storage = _storages.Get(storageId)
                      ?? throw new ServiceException($"Storage '{storageId}' was not found.");
        var name = StorageProviderFactory.PasswordSecretName(storage);
        if (string.IsNullOrEmpty(password))
        {
            _secrets.Remove(name);
        }
        else
        {
            _secrets.Set(name, password);
        }

        storage.HasPassword = _secrets.Has(name);
        _storages.Upsert(storage);

        foreach (var job in _jobs.GetAll())
        {
            var changed = false;
            for (var i = 0; i < job.Targets.Count; i++)
            {
                if (!string.Equals(job.Targets[i].Id, storageId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                job.Targets[i].HasPassword = storage.HasPassword;
                changed = true;
                _secrets.Remove(StorageProviderFactory.LegacyPasswordSecretName(job, job.Targets[i]));
            }
            if (changed)
            {
                _jobs.Upsert(job);
            }
        }
        return Task.CompletedTask;
    }

    private void MigrateLegacyStorageSecrets()
    {
        foreach (var job in _jobs.GetAll())
        {
            foreach (var target in job.Targets)
            {
                var name = StorageProviderFactory.PasswordSecretName(target);
                if (!_secrets.Has(name) && target.HasPassword)
                {
                    var legacy = _secrets.Get(StorageProviderFactory.LegacyPasswordSecretName(job, target));
                    if (!string.IsNullOrEmpty(legacy))
                    {
                        _secrets.Set(name, legacy);
                    }
                }
            }
        }
    }

    private static StorageTargetDto CopyStorage(StorageTargetDto storage)
        => JsonSerializer.Deserialize<StorageTargetDto>(
               JsonSerializer.Serialize(storage, PipeProtocol.Json), PipeProtocol.Json)!;
}
