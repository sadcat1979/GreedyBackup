namespace GreedyBackup.Core.Files;

/// <summary>A file discovered under a backup source.</summary>
public sealed class FileEntry
{
    public required string FullPath { get; init; }
    public required string RelativePath { get; init; }
    public long Size { get; init; }
    public DateTimeOffset LastWriteUtc { get; init; }
}
