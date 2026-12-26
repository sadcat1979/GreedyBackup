namespace GreedyBackup.Core.Snapshots;

/// <summary>Checks whether a volume can be snapshotted (local fixed NTFS only).</summary>
public static class VolumeInspector
{
    /// <summary>Returns null when the volume is supported, otherwise a human-readable reason.</summary>
    public static string? GetUnsupportedReason(string volumeRoot)
    {
        try
        {
            var info = new DriveInfo(volumeRoot);
            if (!info.IsReady)
            {
                return $"volume {volumeRoot} is not ready";
            }
            if (info.DriveType != DriveType.Fixed)
            {
                return $"volume {volumeRoot} is not a local fixed disk ({info.DriveType})";
            }
            if (!string.Equals(info.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            {
                return $"volume {volumeRoot} is not NTFS ({info.DriveFormat})";
            }
            return null;
        }
        catch (Exception ex)
        {
            return $"volume {volumeRoot} cannot be inspected: {ex.Message}";
        }
    }

    public static bool IsSupported(string volumeRoot) => GetUnsupportedReason(volumeRoot) is null;
}
