using System.Management;

namespace GreedyBackup.Core.Snapshots;

/// <summary>
/// Fallback snapshot provider using WMI Win32_ShadowCopy.Create.
/// No writer coordination and no VSS_CTX_BACKUP context: use only when AlphaVSS is unavailable.
/// </summary>
public sealed class WmiShadowCopyProvider : ISnapshotProvider
{
    private const int Ok = 0;

    public string Name => "WMI";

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

        var created = new List<(string Volume, string ShadowId, string DeviceObject)>();
        try
        {
            using var shadowClass = new ManagementClass("Win32_ShadowCopy");
            shadowClass.Scope.Options.EnablePrivileges = true;

            foreach (var root in roots)
            {
                using var inParams = shadowClass.GetMethodParameters("Create");
                inParams["Volume"] = root;
                inParams["Context"] = "ClientAccessible";

                using var outParams = shadowClass.InvokeMethod("Create", inParams, null);
                var returnValue = Convert.ToInt32(outParams["ReturnValue"]);
                if (returnValue != Ok)
                {
                    throw new SnapshotException(
                        $"Win32_ShadowCopy.Create failed for {root} with code {returnValue}.");
                }

                var shadowId = Convert.ToString(outParams["ShadowID"]) ?? string.Empty;
                var device = ResolveDeviceObject(shadowId);
                if (string.IsNullOrEmpty(device))
                {
                    throw new SnapshotException($"Shadow copy {shadowId} for {root} has no device object.");
                }

                created.Add((root, shadowId, device));
            }

            var setGuid = Guid.NewGuid();
            var map = created.ToDictionary(c => c.Volume, c => c.DeviceObject, StringComparer.OrdinalIgnoreCase);
            return new WmiSnapshotSet(setGuid, map);
        }
        catch (SnapshotException)
        {
            DeleteCreated(created);
            throw;
        }
        catch (Exception ex)
        {
            DeleteCreated(created);
            throw new SnapshotException($"WMI shadow copy failed: {ex.Message}", ex);
        }
    }

    /// <summary>Deletes an orphaned shadow copy by its device object. Used by the orphan cleaner.</summary>
    public static bool TryDeleteByDeviceObject(string deviceObject)
    {
        try
        {
            var query = new ObjectQuery(
                $"SELECT * FROM Win32_ShadowCopy WHERE DeviceObject = '{Escape(deviceObject)}'");
            using var searcher = new ManagementObjectSearcher(query);
            foreach (var obj in searcher.Get())
            {
                using var shadow = (ManagementObject)obj;
                shadow.Delete();
                return true;
            }
            return true; // Already gone.
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolveDeviceObject(string shadowId)
    {
        using var searcher = new ManagementObjectSearcher(
            $"SELECT DeviceObject FROM Win32_ShadowCopy WHERE ID = '{Escape(shadowId)}'");
        foreach (var obj in searcher.Get())
        {
            using var shadow = (ManagementObject)obj;
            return Convert.ToString(shadow["DeviceObject"]);
        }
        return null;
    }

    private static void DeleteCreated(List<(string Volume, string ShadowId, string DeviceObject)> created)
    {
        foreach (var item in created)
        {
            TryDeleteByDeviceObject(item.DeviceObject);
        }
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");
}

internal sealed class WmiSnapshotSet : ISnapshotSet
{
    private readonly Dictionary<string, string> _volumeSnapshots;
    private readonly Dictionary<string, char> _mountLetters = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public Guid SetId { get; }

    public IReadOnlyDictionary<string, string> VolumeSnapshots => _volumeSnapshots;

    public WmiSnapshotSet(Guid setId, Dictionary<string, string> volumeSnapshots)
    {
        SetId = setId;
        _volumeSnapshots = volumeSnapshots;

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

        var normalized = GreedyBackup.Core.Files.PathUtil.FromExtended(originalPath);
        var remainder = normalized.Length > root.Length ? normalized[root.Length..] : string.Empty;
        return letter + ":\\" + remainder.TrimStart('\\');
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        UnmountAll();
        foreach (var device in _volumeSnapshots.Values)
        {
            WmiShadowCopyProvider.TryDeleteByDeviceObject(device);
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
