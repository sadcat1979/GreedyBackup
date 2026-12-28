using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Contracts;

/// <summary>
/// RPC surface exposed by the service over a Named Pipe.
/// Request/response messages are serialized as UTF-8 JSON frames:
/// [int32 length][json payload].
/// </summary>
public interface IBackupServiceApi
{
    Task<IReadOnlyList<JobDto>> GetJobsAsync(CancellationToken ct = default);
    Task<JobDto> SaveJobAsync(JobDto job, CancellationToken ct = default);
    Task DeleteJobAsync(string jobId, CancellationToken ct = default);

    Task<IReadOnlyList<StorageTargetDto>> GetStoragesAsync(CancellationToken ct = default);
    Task<StorageTargetDto> SaveStorageAsync(StorageTargetDto storage, CancellationToken ct = default);
    Task DeleteStorageAsync(string storageId, CancellationToken ct = default);

    /// <summary>Service-wide settings, including the current temporary work directory.</summary>
    Task<ServiceSettingsDto> GetSettingsAsync(CancellationToken ct = default);

    /// <summary>
    /// Sets the temporary directory used for archives/restore/verification. Service validates
    /// that the directory is absolute and writable. Null or whitespace resets to the default.
    /// </summary>
    Task<ServiceSettingsDto> SetWorkDirectoryAsync(string? workDirectory, CancellationToken ct = default);

    Task StartJobAsync(string jobId, CancellationToken ct = default);
    Task CancelJobAsync(string jobId, CancellationToken ct = default);
    Task<IReadOnlyList<JobStatusDto>> GetStatusesAsync(CancellationToken ct = default);
    Task<JobStatusDto> GetJobStatusAsync(string jobId, CancellationToken ct = default);

    Task<IReadOnlyList<BackupPointDto>> GetBackupPointsAsync(string jobId, CancellationToken ct = default);
    Task<IReadOnlyList<ManifestEntryDto>> GetManifestAsync(string backupPointId, CancellationToken ct = default);
    Task VerifyArchiveAsync(string backupPointId, CancellationToken ct = default);

    Task<IReadOnlyList<LogEntryDto>> GetLogsAsync(int skip, int take, string? level, string? jobId, CancellationToken ct = default);
    Task ClearLogsAsync(CancellationToken ct = default);

    /// <summary>
    /// Tests a storage target. When storageId is given, the stored password of the target is
    /// used (unless password is passed explicitly).
    /// </summary>
    Task<TestConnectionResultDto> TestStorageAsync(StorageTargetDto target, string? storageId = null, string? password = null, CancellationToken ct = default);

    /// <summary>Sets (or clears, when null) the archive password. The secret is stored DPAPI-protected.</summary>
    Task SetArchivePasswordAsync(string jobId, string? password, CancellationToken ct = default);

    /// <summary>Sets (or clears, when null) the password of a shared storage destination.</summary>
    Task SetStoragePasswordAsync(string storageId, string? password, CancellationToken ct = default);

    /// <summary>Full file list of a backup point as of that moment (manifests applied along the chain).</summary>
    Task<IReadOnlyList<ManifestEntryDto>> GetRestoreFilesAsync(string jobId, string backupPointId, CancellationToken ct = default);

    Task StartRestoreAsync(RestoreRequestDto request, CancellationToken ct = default);
    Task<RestoreProgressDto> GetRestoreProgressAsync(string jobId, CancellationToken ct = default);
}
