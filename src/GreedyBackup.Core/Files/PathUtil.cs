namespace GreedyBackup.Core.Files;

/// <summary>Helpers for Windows paths: normalization, long-path prefixes.</summary>
public static class PathUtil
{
    /// <summary>Returns a full path without a trailing separator (except for drive roots like C:\).</summary>
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Path is empty.", nameof(path));
        }

        var full = Path.GetFullPath(path);
        if (full.Length > 3)
        {
            full = full.TrimEnd('\\', '/');
        }
        return full;
    }

    /// <summary>Adds the \\?\ (or \\?\UNC\) prefix so paths longer than MAX_PATH work.</summary>
    public static string ToExtended(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path;
        }
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + path[2..];
        }
        return @"\\?\" + path;
    }

    /// <summary>Removes the \\?\ prefix.</summary>
    public static string FromExtended(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
        {
            return @"\\" + path[8..];
        }
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path[4..];
        }
        return path;
    }
}
