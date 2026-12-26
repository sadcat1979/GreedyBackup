using GreedyBackup.Core.Files;

namespace GreedyBackup.Core.Snapshots;

/// <summary>Path mapping helpers for shadow copy device objects.</summary>
public static class SnapshotPathMapper
{
    /// <summary>
    /// Extracts the volume root ("C:\") for a local path. Returns false for UNC paths
    /// and paths without a drive letter.
    /// </summary>
    public static bool TryGetVolumeRoot(string path, out string volumeRoot)
    {
        volumeRoot = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = PathUtil.FromExtended(path);
        if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false; // UNC path.
        }

        var root = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(root) || root.Length < 3 || root[1] != ':')
        {
            return false;
        }

        volumeRoot = root.ToUpperInvariant();
        return true;
    }

    /// <summary>
    /// Maps an original path to the same location inside a snapshot device object.
    /// Example: C:\Data\a.txt + \\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy3
    ///          -> \\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy3\Data\a.txt
    /// </summary>
    public static string Map(string volumeRoot, string snapshotDeviceObject, string originalPath)
    {
        var normalized = PathUtil.FromExtended(originalPath);
        if (!normalized.StartsWith(volumeRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new SnapshotException($"Path '{originalPath}' does not belong to volume '{volumeRoot}'.");
        }

        var remainder = normalized[volumeRoot.Length..].TrimStart('\\');
        var device = snapshotDeviceObject.TrimEnd('\\');
        return remainder.Length == 0 ? device : device + "\\" + remainder;
    }

    /// <summary>Normalizes a volume root to the "C:\" form.</summary>
    public static string NormalizeVolumeRoot(string volume)
    {
        var normalized = PathUtil.FromExtended(volume.Trim());
        var root = Path.GetPathRoot(normalized) ?? normalized;
        if (root.Length == 2 && root[1] == ':')
        {
            root += "\\";
        }
        return root.ToUpperInvariant();
    }
}
