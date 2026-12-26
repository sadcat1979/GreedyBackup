namespace GreedyBackup.Core.Storage;

/// <summary>
/// Storage provider for an SMB share (UNC path).
/// Optionally authenticates with explicit credentials via <see cref="SmbConnection"/>.
/// </summary>
public sealed class SmbStorageProvider : FileSystemStorageProvider
{
    public SmbStorageProvider(
        string uncPath,
        string? domain = null,
        string? username = null,
        string? password = null,
        int retryCount = 3,
        TimeSpan? retryDelay = null,
        int throttleKbps = 0)
        : base(
            uncPath,
            retryCount,
            retryDelay,
            throttleKbps,
            SmbConnection.Connect(uncPath, domain, username, password))
    {
    }
}
