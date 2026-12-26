namespace GreedyBackup.Core.Storage;

/// <summary>
/// Storage provider for a local folder (including external drives).
/// Uploads go to a temporary ".gbtmp" name and are renamed on completion.
/// </summary>
public sealed class LocalFolderStorageProvider : FileSystemStorageProvider
{
    public LocalFolderStorageProvider(string root, int retryCount = 3, TimeSpan? retryDelay = null, int throttleKbps = 0)
        : base(root, retryCount, retryDelay, throttleKbps)
    {
    }
}
