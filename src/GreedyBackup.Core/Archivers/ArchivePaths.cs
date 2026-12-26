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
}
