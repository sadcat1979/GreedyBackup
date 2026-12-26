namespace GreedyBackup.Core.Archivers;

/// <summary>Locates 7za.exe next to the application, in a "7zip" subfolder or on PATH.</summary>
public static class SevenZipLocator
{
    public static string? Find(string? baseDirectory = null)
    {
        var baseDir = baseDirectory ?? AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "7za.exe"),
            Path.Combine(baseDir, "7zip", "7za.exe"),
            Path.Combine(baseDir, "third_party", "7zip", "7za.exe"),
            Path.Combine(baseDir, "..", "third_party", "7zip", "7za.exe"),
        };

        foreach (var candidate in candidates)
        {
            var full = Path.GetFullPath(candidate);
            if (File.Exists(full))
            {
                return full;
            }
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim(), "7za.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Ignore malformed PATH entries.
            }
        }

        return null;
    }
}
