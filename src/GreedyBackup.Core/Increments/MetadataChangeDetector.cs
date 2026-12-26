using System.Security.Cryptography;
using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Files;

namespace GreedyBackup.Core.Increments;

/// <summary>
/// Detects added, modified, deleted and renamed files.
/// Changes are detected by size + last write time, optionally verified by SHA-256.
/// A rename is a deleted + added pair with the same size, timestamp and (when enabled) hash.
/// </summary>
public sealed class MetadataChangeDetector : IChangeDetector
{
    private static readonly IReadOnlyDictionary<string, ManifestEntryDto> NoPrevious =
        new Dictionary<string, ManifestEntryDto>(StringComparer.OrdinalIgnoreCase);

    public ChangeSet Detect(
        ManifestState? previous,
        IReadOnlyList<FileEntry> current,
        bool computeSha256,
        CancellationToken ct = default)
    {
        var prev = previous?.Entries ?? NoPrevious;
        var currentPaths = new HashSet<string>(current.Select(e => e.FullPath), StringComparer.OrdinalIgnoreCase);
        var changes = new List<ManifestEntryDto>();
        var added = new List<(FileEntry File, string? Sha)>();
        var modified = 0;
        var unchanged = 0;

        foreach (var f in current)
        {
            ct.ThrowIfCancellationRequested();

            if (!prev.TryGetValue(f.FullPath, out var p))
            {
                added.Add((f, computeSha256 ? ComputeSha256(f.ReadFrom) : null));
                continue;
            }

            var changed = p.Size != f.Size || p.LastWriteUtc != f.LastWriteUtc;
            string? sha = null;
            if (computeSha256)
            {
                sha = ComputeSha256(f.ReadFrom);
                if (!string.Equals(sha, p.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    changed = true;
                }
            }

            if (changed)
            {
                changes.Add(new ManifestEntryDto
                {
                    Path = f.FullPath,
                    EntryType = "File",
                    Size = f.Size,
                    LastWriteUtc = f.LastWriteUtc,
                    Sha256 = sha,
                    ChangeKind = ChangeKinds.Modified,
                });
                modified++;
            }
            else
            {
                unchanged++;
            }
        }

        var deleted = prev.Values
            .Where(p => p.EntryType == "File" && !currentPaths.Contains(p.Path))
            .ToList();

        var addedCount = 0;
        var renamed = 0;

        foreach (var (file, sha) in added)
        {
            var match = deleted.FirstOrDefault(d => SameSignature(d, file, sha));
            if (match is not null)
            {
                deleted.Remove(match);
                changes.Add(new ManifestEntryDto
                {
                    Path = file.FullPath,
                    PreviousPath = match.Path,
                    EntryType = "File",
                    Size = file.Size,
                    LastWriteUtc = file.LastWriteUtc,
                    Sha256 = sha,
                    ChangeKind = ChangeKinds.Renamed,
                });
                renamed++;
            }
            else
            {
                changes.Add(new ManifestEntryDto
                {
                    Path = file.FullPath,
                    EntryType = "File",
                    Size = file.Size,
                    LastWriteUtc = file.LastWriteUtc,
                    Sha256 = sha,
                    ChangeKind = ChangeKinds.Added,
                });
                addedCount++;
            }
        }

        foreach (var d in deleted)
        {
            changes.Add(new ManifestEntryDto
            {
                Path = d.Path,
                EntryType = "File",
                Size = d.Size,
                LastWriteUtc = d.LastWriteUtc,
                Sha256 = d.Sha256,
                ChangeKind = ChangeKinds.Deleted,
            });
        }

        return new ChangeSet
        {
            Changes = changes,
            Added = addedCount,
            Modified = modified,
            Deleted = deleted.Count,
            Renamed = renamed,
            Unchanged = unchanged,
        };
    }

    private static bool SameSignature(ManifestEntryDto deleted, FileEntry added, string? addedSha)
    {
        if (deleted.Size != added.Size || deleted.LastWriteUtc != added.LastWriteUtc)
        {
            return false;
        }
        if (addedSha is not null && deleted.Sha256 is not null &&
            !string.Equals(addedSha, deleted.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }

    public static string ComputeSha256(string path)
    {
        using var stream = new FileStream(
            PathUtil.ToExtended(path),
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            1 << 16,
            FileOptions.SequentialScan);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
