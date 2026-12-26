namespace GreedyBackup.Core.Files;

/// <summary>A file discovered under a backup source.</summary>
public sealed class FileEntry
{
    public required string FullPath { get; init; }
    public required string RelativePath { get; init; }
    public long Size { get; init; }
    public DateTimeOffset LastWriteUtc { get; init; }

    /// <summary>
    /// Optional path used to read the file content. Set when the file is read from a VSS snapshot
    /// while FullPath keeps the original location for manifests.
    /// </summary>
    public string? ReadPath { get; init; }

    /// <summary>Path to open for reading (snapshot path when present, otherwise FullPath).</summary>
    public string ReadFrom => ReadPath ?? FullPath;
}
