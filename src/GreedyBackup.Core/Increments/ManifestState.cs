using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Core.Increments;

/// <summary>
/// Reconstructs the full file state of a point in time by applying manifests
/// along the chain Full -> Incremental -> Incremental.
/// </summary>
public sealed class ManifestState
{
    private readonly Dictionary<string, ManifestEntryDto> _entries;

    private ManifestState(Dictionary<string, ManifestEntryDto> entries) => _entries = entries;

    public IReadOnlyDictionary<string, ManifestEntryDto> Entries => _entries;

    public static ManifestState Empty { get; } =
        new(new Dictionary<string, ManifestEntryDto>(StringComparer.OrdinalIgnoreCase));

    /// <summary>State right after a full backup.</summary>
    public static ManifestState FromFull(IEnumerable<ManifestEntryDto> fullEntries)
    {
        var entries = new Dictionary<string, ManifestEntryDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in fullEntries)
        {
            if (e.ChangeKind != ChangeKinds.Deleted)
            {
                entries[e.Path] = e;
            }
        }
        return new ManifestState(entries);
    }

    /// <summary>Applies an incremental manifest (Added/Modified/Deleted/Renamed/Unchanged).</summary>
    public ManifestState Apply(IEnumerable<ManifestEntryDto> changes)
    {
        var entries = new Dictionary<string, ManifestEntryDto>(_entries, StringComparer.OrdinalIgnoreCase);
        foreach (var c in changes)
        {
            switch (c.ChangeKind)
            {
                case ChangeKinds.Deleted:
                    entries.Remove(c.Path);
                    break;
                case ChangeKinds.Renamed:
                    if (!string.IsNullOrEmpty(c.PreviousPath))
                    {
                        entries.Remove(c.PreviousPath);
                    }
                    entries[c.Path] = c;
                    break;
                default:
                    entries[c.Path] = c;
                    break;
            }
        }
        return new ManifestState(entries);
    }
}
