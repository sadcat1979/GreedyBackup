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
}
