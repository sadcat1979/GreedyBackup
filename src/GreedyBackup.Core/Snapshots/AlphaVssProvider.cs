using Alphaleonis.Win32.Vss;

namespace GreedyBackup.Core.Snapshots;

/// <summary>
/// Primary snapshot provider backed by the VSS COM API through AlphaVSS.
/// Creates one snapshot set for all volumes, with writer participation
/// (VSS_CTX_BACKUP context), so application writers flush their data.
/// </summary>
public sealed class AlphaVssProvider : ISnapshotProvider
{
    public string Name => "AlphaVSS";

    public ISnapshotSet CreateSnapshotSet(IEnumerable<string> volumes)
    {
        var roots = volumes
            .Select(SnapshotPathMapper.NormalizeVolumeRoot)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (roots.Count == 0)
        {
            throw new SnapshotException("No volumes supplied for the snapshot set.");
        }

        IVssBackupComponents? backup = null;
        var setCreated = false;
        try
        {
            var factory = VssFactoryProvider.Default.GetVssFactory();
            backup = factory.CreateVssBackupComponents();

            backup.InitializeForBackup(null);
            backup.SetContext(VssSnapshotContext.Backup);
            backup.SetBackupState(false, false, VssBackupType.Full, false);

            // Writers participate in the backup context: let them flush before the snapshot is taken.
            backup.GatherWriterMetadata();

            var setGuid = backup.StartSnapshotSet();
            setCreated = true;

            var snapshotIds = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                if (!backup.IsVolumeSupported(root))
                {
                    throw new SnapshotException($"Volume {root} is not supported by any VSS provider.");
                }
                snapshotIds[root] = backup.AddToSnapshotSet(root);
            }

            backup.PrepareForBackup();
            backup.DoSnapshotSet();

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (root, id) in snapshotIds)
            {
                var props = backup.GetSnapshotProperties(id);
                if (string.IsNullOrEmpty(props.SnapshotDeviceObject))
                {
                    throw new SnapshotException($"VSS returned no device object for volume {root}.");
                }
                map[root] = props.SnapshotDeviceObject;
            }

            backup.BackupComplete();

            var result = new AlphaVssSnapshotSet(backup, setGuid, map);
            backup = null; // ownership transferred
            return result;
        }
        catch (SnapshotException)
        {
            CleanupFailed(backup, setCreated);
            throw;
        }
        catch (Exception ex)
        {
            CleanupFailed(backup, setCreated);
            throw new SnapshotException($"AlphaVSS snapshot failed: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Deletes a snapshot set left behind by a previous run of the service.
    /// Returns true when the set was deleted (or no longer exists).
    /// </summary>
    public static bool TryDeleteOrphanSet(Guid setGuid)
    {
        IVssBackupComponents? backup = null;
        try
        {
            var factory = VssFactoryProvider.Default.GetVssFactory();
            backup = factory.CreateVssBackupComponents();
            backup.InitializeForBackup(null);
            backup.SetContext(VssSnapshotContext.Backup);

            var remaining = backup.QuerySnapshots()
                .Count(p => p.SnapshotSetId == setGuid);
            if (remaining == 0)
            {
                return true; // Already gone.
            }

            backup.DeleteSnapshotSet(setGuid, forceDelete: true);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            try
            {
                backup?.Dispose();
            }
            catch
            {
                // Ignore dispose failures on cleanup path.
            }
        }
    }

    private static void CleanupFailed(IVssBackupComponents? backup, bool setCreated)
    {
        if (backup is null)
        {
            return;
        }
        try
        {
            if (setCreated)
            {
                try
                {
                    backup.AbortBackup();
                }
                catch
                {
                    // AbortBackup may fail if the backup was not prepared.
                }
            }
        }
        catch
        {
            // Ignore.
        }
        finally
        {
            try
            {
                backup.Dispose();
            }
            catch
            {
                // Ignore.
            }
        }
    }
}

internal sealed class AlphaVssSnapshotSet : ISnapshotSet
{
    private readonly IVssBackupComponents _backup;
    private readonly Dictionary<string, string> _volumeSnapshots;
    private readonly Dictionary<string, char> _mountLetters = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public Guid SetId { get; }

    public IReadOnlyDictionary<string, string> VolumeSnapshots => _volumeSnapshots;

    public AlphaVssSnapshotSet(
        IVssBackupComponents backup,
        Guid setId,
        Dictionary<string, string> volumeSnapshots)
    {
        _backup = backup;
        SetId = setId;
        _volumeSnapshots = volumeSnapshots;

        // Mount each snapshot on a drive letter so 7-Zip (which strips \\?\) can read it.
        try
        {
            foreach (var (volume, device) in volumeSnapshots)
            {
                _mountLetters[volume] = SnapshotVolumeMounter.Mount(device);
            }
        }
        catch
        {
            UnmountAll();
            throw;
        }
    }

    public string MapPath(string originalPath)
    {
        if (!SnapshotPathMapper.TryGetVolumeRoot(originalPath, out var root))
        {
            throw new SnapshotException($"Path '{originalPath}' is not on a local volume.");
        }
        if (!_volumeSnapshots.TryGetValue(root, out var device))
        {
            throw new SnapshotException($"Volume {root} is not part of the snapshot set.");
        }
        return SnapshotPathMapper.Map(root, device, originalPath);
    }

    public string MapPathForArchiver(string originalPath)
    {
        if (!SnapshotPathMapper.TryGetVolumeRoot(originalPath, out var root))
        {
            return MapPath(originalPath);
        }
        if (!_mountLetters.TryGetValue(root, out var letter))
        {
            return MapPath(originalPath);
        }

        var normalized = PathUtilFromExtended(originalPath);
        var remainder = normalized.Length > root.Length ? normalized[root.Length..] : string.Empty;
        return letter + ":\\" + remainder.TrimStart('\\');
    }

    private static string PathUtilFromExtended(string path) => GreedyBackup.Core.Files.PathUtil.FromExtended(path);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        UnmountAll();

        try
        {
            _backup.DeleteSnapshotSet(SetId, forceDelete: true);
        }
        catch
        {
            // The set may already be gone; nothing else to do.
        }

        try
        {
            _backup.Dispose();
        }
        catch
        {
            // Ignore dispose failures.
        }
    }

    private void UnmountAll()
    {
        foreach (var letter in _mountLetters.Values)
        {
            try
            {
                SnapshotVolumeMounter.Unmount(letter);
            }
            catch
            {
                // Best effort.
            }
        }
        _mountLetters.Clear();
    }
}
