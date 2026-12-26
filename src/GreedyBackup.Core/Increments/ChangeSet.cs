using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Core.Increments;

/// <summary>Result of comparing the current file set with the previous manifest.</summary>
public sealed class ChangeSet
{
    /// <summary>Entries to store in the manifest of the new point (changed files only).</summary>
    public required IReadOnlyList<ManifestEntryDto> Changes { get; init; }
    public int Added { get; init; }
    public int Modified { get; init; }
    public int Deleted { get; init; }
    public int Renamed { get; init; }
    public int Unchanged { get; init; }

    public bool HasChanges => Added + Modified + Deleted + Renamed > 0;
}
