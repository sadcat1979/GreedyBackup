namespace GreedyBackup.Core.Files;

/// <summary>
/// Walks backup sources, applies include/exclude masks and skips reparse points
/// (symlinks/junctions) to avoid cycles. Supports long paths and Unicode.
/// </summary>
public sealed class FileEnumerator
{
    public IReadOnlyList<FileEntry> Enumerate(
        string source,
        IReadOnlyList<string>? includeMasks = null,
        IReadOnlyList<string>? excludeMasks = null,
        Action<string>? onWarning = null,
        CancellationToken ct = default)
    {
        includeMasks ??= Array.Empty<string>();
        excludeMasks ??= Array.Empty<string>();

        var root = PathUtil.Normalize(source);
        excludeMasks = ResolveExclusionMasks(root, excludeMasks);
        var result = new List<FileEntry>();

        if (File.Exists(root))
        {
            var name = Path.GetFileName(root);
            if (MaskMatcher.IsIncluded(name, name, includeMasks) && !MaskMatcher.IsExcluded(name, name, excludeMasks))
            {
                var info = new FileInfo(PathUtil.ToExtended(root));
                result.Add(new FileEntry
                {
                    FullPath = root,
                    RelativePath = name,
                    Size = info.Length,
                    LastWriteUtc = new DateTimeOffset(info.LastWriteTimeUtc),
                });
            }
            return result;
        }

        if (!Directory.Exists(root))
        {
            onWarning?.Invoke($"Source not found: {root}");
            return result;
        }

        var stack = new Stack<(DirectoryInfo Dir, string Relative)>();
        stack.Push((new DirectoryInfo(PathUtil.ToExtended(root)), string.Empty));

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, relativeDir) = stack.Pop();

            FileSystemInfo[] children;
            try
            {
                children = dir.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                onWarning?.Invoke($"Cannot read directory {PathUtil.FromExtended(dir.FullName)}: {ex.Message}");
                continue;
            }

            foreach (var child in children)
            {
                ct.ThrowIfCancellationRequested();

                var relative = relativeDir.Length == 0 ? child.Name : relativeDir + "\\" + child.Name;
                var isReparse = (child.Attributes & FileAttributes.ReparsePoint) != 0;

                if (child is DirectoryInfo)
                {
                    if (isReparse)
                    {
                        // Do not follow symlinks/junctions: prevents cycles and escaping the source tree.
                        onWarning?.Invoke($"Skipping reparse point directory: {PathUtil.FromExtended(child.FullName)}");
                        continue;
                    }

                    if (MaskMatcher.IsExcluded(relative, child.Name, excludeMasks))
                    {
                        continue;
                    }

                    stack.Push(((DirectoryInfo)child, relative));
                }
                else if (child is FileInfo file)
                {
                    if (isReparse)
                    {
                        onWarning?.Invoke($"Skipping symlink file: {PathUtil.FromExtended(file.FullName)}");
                        continue;
                    }

                    if (!MaskMatcher.IsIncluded(relative, file.Name, includeMasks))
                    {
                        continue;
                    }
                    if (MaskMatcher.IsExcluded(relative, file.Name, excludeMasks))
                    {
                        continue;
                    }

                    result.Add(new FileEntry
                    {
                        FullPath = PathUtil.FromExtended(file.FullName),
                        RelativePath = relative,
                        Size = file.Length,
                        LastWriteUtc = new DateTimeOffset(file.LastWriteTimeUtc),
                    });
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Converts absolute folder/file paths in exclusion masks into masks relative to the source.
    /// This lets the client store a folder chosen with the folder picker directly in ExcludeMasks,
    /// while ordinary name/glob masks and relative path masks keep working as before.
    /// </summary>
    public static IReadOnlyList<string> ResolveExclusionMasks(string source, IReadOnlyList<string> patterns)
    {
        if (patterns.Count == 0)
        {
            return patterns;
        }

        var sourceFull = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(PathUtil.FromExtended(source.Trim())));
        var resolved = new List<string>();
        foreach (var raw in patterns)
        {
            var pattern = (raw ?? string.Empty).Trim().Trim('"');
            if (pattern.Length == 0)
            {
                continue;
            }

            pattern = Environment.ExpandEnvironmentVariables(pattern).Trim();
            if (!Path.IsPathFullyQualified(pattern))
            {
                resolved.Add(TrimTrailingSeparators(pattern));
                continue;
            }

            string excluded;
            try
            {
                excluded = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pattern));
            }
            catch
            {
                // Invalid path syntax: keep it as a harmless ordinary mask.
                resolved.Add(TrimTrailingSeparators(pattern));
                continue;
            }

            if (IsSameOrUnder(sourceFull, excluded))
            {
                // The source itself (or a file inside an excluded absolute folder) is excluded.
                resolved.Add("*");
            }
            else if (IsSameOrUnder(excluded, sourceFull))
            {
                var relative = Path.GetRelativePath(sourceFull, excluded);
                if (relative is not ("." or ""))
                {
                    resolved.Add(relative);
                }
            }
            // Absolute paths outside this source do not affect it.
        }
        return resolved;
    }

    private static bool IsSameOrUnder(string path, string parent)
    {
        if (string.Equals(path, parent, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var prefix = parent.EndsWith(Path.DirectorySeparatorChar)
            ? parent
            : parent + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string TrimTrailingSeparators(string pattern)
        => pattern.TrimEnd('\\', '/');
}
