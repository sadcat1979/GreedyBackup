namespace GreedyBackup.Core.Snapshots;

/// <summary>Creates Volume Shadow Copy snapshot sets for one or more volumes.</summary>
public interface ISnapshotProvider
{
    /// <summary>Provider name for logging and persistence ("AlphaVSS", "WMI").</summary>
    string Name { get; }

    /// <summary>
    /// Creates a single snapshot set covering all <paramref name="volumes"/>.
    /// Volumes are roots such as <c>C:\</c>.
    /// </summary>
    ISnapshotSet CreateSnapshotSet(IEnumerable<string> volumes);
}

/// <summary>A created snapshot set. Disposing it deletes the shadow copies.</summary>
public interface ISnapshotSet : IDisposable
{
    /// <summary>Identifier of the snapshot set (VSS snapshot set id, or a generated id for WMI).</summary>
    Guid SetId { get; }

    /// <summary>Volume root ("C:\") to snapshot device object ("\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN").</summary>
    IReadOnlyDictionary<string, string> VolumeSnapshots { get; }

    /// <summary>Maps an original file path to its path inside the snapshot (\\?\GLOBALROOT\...).</summary>
    string MapPath(string originalPath);

    /// <summary>
    /// Maps an original file path to a path readable by external tools (7-Zip), i.e. through
    /// a drive letter that is mounted on the shadow copy. Falls back to MapPath when no mount exists.
    /// </summary>
    string MapPathForArchiver(string originalPath);
}

/// <summary>Raised when a snapshot set cannot be created.</summary>
public sealed class SnapshotException : Exception
{
    public SnapshotException(string message) : base(message)
    {
    }

    public SnapshotException(string message, Exception inner) : base(message, inner)
    {
    }
}
