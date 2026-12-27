namespace GreedyBackup.Core.Archivers;

/// <summary>
/// Path math shared by the archiver and the restore engine.
/// The archiver stores files relative to the common base directory of the file list;
/// restore needs the same base to map manifest paths back to entries inside the archive.
/// </summary>
public static class ArchivePaths
{
    /// <summary>
    /// Returns the deepest directory that contains all files, or null when the files
    /// span multiple drives (a single archive cannot preserve such paths).
    /// </summary>
    public static string? GetCommonBase(IReadOnlyList<string> files)
    {
        var dirs = files
            .Select(f => Path.GetDirectoryName(f))
            .Where(d => !string.IsNullOrEmpty(d))
            .Select(d => d!)
            .ToList();
        if (dirs.Count == 0)
        {
            return null;
        }

        var root0 = Path.GetPathRoot(dirs[0]);
        if (string.IsNullOrEmpty(root0))
        {
            return null;
        }
        if (dirs.Any(d => !string.Equals(Path.GetPathRoot(d), root0, StringComparison.OrdinalIgnoreCase)))
        {
            return null; // Different drives: no common base.
        }

        string[]? common = null;
        foreach (var dir in dirs)
        {
            var root = Path.GetPathRoot(dir) ?? root0;
            var rel = dir.Length > root.Length ? dir[root.Length..] : string.Empty;
            var segments = rel.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);

            if (common is null)
            {
                common = segments;
                continue;
            }

            var len = Math.Min(common.Length, segments.Length);
            var i = 0;
            while (i < len && common[i].Equals(segments[i], StringComparison.OrdinalIgnoreCase))
            {
                i++;
            }
            common = common.Take(i).ToArray();
        }

        if (common is null || common.Length == 0)
        {
            return root0;
        }
        return root0 + string.Join("\\", common);
    }

    /// <summary>
    /// Maps an absolute path stored with 7-Zip -spf to the path 7-Zip creates on extraction.
    /// 7-Zip replaces ':' in the drive prefix with '_': "C:\Data\a.txt" -> "C_\Data\a.txt".
    /// UNC paths are kept relative to the extraction directory.
    /// </summary>
    public static string ToExtractedRelativePath(string archivePath)
    {
        var normalized = archivePath.Replace('/', '\\');
        if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return normalized.TrimStart('\\').Replace('\\', Path.DirectorySeparatorChar);
        }

        if (normalized.Length >= 2 && normalized[1] == ':')
        {
            normalized = normalized[0] + "_" + normalized[2..];
        }
        return normalized.TrimStart('\\').Replace('\\', Path.DirectorySeparatorChar);
    }

    /// <summary>
    /// Translates an original manifest path to the path stored in an absolute archive.
    /// When files were read from a mounted VSS snapshot, the original drive root (C:\) was
    /// replaced by the temporary mount root (for example Z:\); the map persisted with the
    /// backup point records that substitution.
    /// </summary>
    public static string MapArchivePath(string originalPath, IReadOnlyDictionary<string, string>? roots)
    {
        if (roots is null || roots.Count == 0)
        {
            return originalPath;
        }

        var root = Path.GetPathRoot(originalPath);
        if (string.IsNullOrEmpty(root))
        {
            return originalPath;
        }

        foreach (var pair in roots)
        {
            if (!string.Equals(pair.Key, root, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var remainder = originalPath[root.Length..].TrimStart('\\', '/');
            return remainder.Length == 0 ? pair.Value : Path.Combine(pair.Value, remainder);
        }

        return originalPath;
    }
}
