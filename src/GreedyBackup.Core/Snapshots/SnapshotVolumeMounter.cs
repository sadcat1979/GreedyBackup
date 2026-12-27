using System.Runtime.InteropServices;

namespace GreedyBackup.Core.Snapshots;

/// <summary>
/// Exposes a shadow copy device object as a drive letter using DefineDosDevice.
/// 7-Zip strips the \\?\ prefix and cannot read \\?\GLOBALROOT paths, so archives are built
/// from the mounted letter while the manifest keeps the original paths.
/// </summary>
public static class SnapshotVolumeMounter
{
    private const uint DddRawTargetPath = 0x00000001;
    private const uint DddRemoveDefinition = 0x00000002;
    private const uint DddExactMatchOnRemove = 0x00000004;

    private static readonly object Sync = new();
    private static readonly HashSet<char> BusyLetters = new();
    private static readonly Dictionary<char, string> MountedTargets = new();

    /// <summary>
    /// Converts a VSS device object (\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN)
    /// into the raw NT target (\Device\HarddiskVolumeShadowCopyN).
    /// </summary>
    public static string ToRawTarget(string deviceObject)
    {
        const string prefix = @"\\?\GLOBALROOT";
        var value = deviceObject.TrimEnd('\\');
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = value[prefix.Length..];
        }
        if (!value.StartsWith('\\'))
        {
            value = "\\" + value;
        }
        return value;
    }

    /// <summary>
    /// Mounts a device object on a free drive letter (from Z: downwards).
    /// Returns the assigned letter (e.g. 'Z').
    /// </summary>
    public static char Mount(string deviceObject)
    {
        var target = ToRawTarget(deviceObject);
        lock (Sync)
        {
            for (var letter = 'Z'; letter >= 'D'; letter--)
            {
                if (BusyLetters.Contains(letter))
                {
                    continue;
                }

                var deviceName = letter + ":";
                if (Directory.Exists(deviceName + "\\"))
                {
                    continue; // Letter is already used by a real drive.
                }

                if (DefineDosDevice(DddRawTargetPath, deviceName, target))
                {
                    BusyLetters.Add(letter);
                    MountedTargets[letter] = target;
                    return letter;
                }
            }
        }

        throw new SnapshotException("No free drive letter is available to mount the shadow copy.");
    }

    public static void Unmount(char letter)
    {
        lock (Sync)
        {
            var removed = false;
            if (MountedTargets.TryGetValue(letter, out var target))
            {
                removed = DefineDosDevice(
                    DddRawTargetPath | DddRemoveDefinition | DddExactMatchOnRemove,
                    letter + ":",
                    target);
            }
            if (!removed)
            {
                // Fall back to removing whatever mapping currently owns the letter.
                DefineDosDevice(DddRawTargetPath | DddRemoveDefinition, letter + ":", null);
            }
            MountedTargets.Remove(letter);
            BusyLetters.Remove(letter);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool DefineDosDevice(uint dwFlags, string lpDeviceName, string? lpTargetPath);
}
