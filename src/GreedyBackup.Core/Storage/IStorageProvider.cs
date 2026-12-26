namespace GreedyBackup.Core.Storage;

public sealed class StorageItem
{
    public required string Key { get; init; }
    public long Size { get; init; }
    public DateTimeOffset? LastModifiedUtc { get; init; }
    public bool IsDirectory { get; init; }
}

public sealed class StorageTestResult
{
    public required bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    public long? LatencyMs { get; init; }
}

/// <summary>Destination of backup archives: local folder, SMB, WebDAV, FTP, FTPS.</summary>
public interface IStorageProvider : IDisposable
{
    /// <summary>Uploads a file; must write to a temporary name and rename atomically.</summary>
    Task UploadAsync(string localPath, string remoteKey, IProgress<double>? progress, CancellationToken ct);

    Task DownloadAsync(string remoteKey, string localPath, IProgress<double>? progress, CancellationToken ct);

    Task<IReadOnlyList<StorageItem>> ListAsync(string prefix, CancellationToken ct);

    Task DeleteAsync(string remoteKey, CancellationToken ct);

    Task<bool> ExistsAsync(string remoteKey, CancellationToken ct);

    Task<StorageTestResult> TestConnectionAsync(CancellationToken ct);
}
