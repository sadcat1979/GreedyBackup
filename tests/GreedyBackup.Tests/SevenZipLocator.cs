namespace GreedyBackup.Tests;

/// <summary>Locates a 7za.exe binary for integration tests.</summary>
public static class SevenZipLocator
{
    public static string? Find()
    {
        // 1. Explicit override.
        var fromEnv = Environment.GetEnvironmentVariable("GREEDYBACKUP_7ZA");
        if (!string.IsNullOrEmpty(fromEnv) && File.Exists(fromEnv))
        {
            return fromEnv;
        }

        // 2. Walk up from the test assembly to the solution root and check third_party/7zip.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "third_party", "7zip", "7za.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            if (File.Exists(Path.Combine(dir.FullName, "GreedyBackup.sln")))
            {
                break;
            }
            dir = dir.Parent;
        }

        // 3. Common install locations.
        var candidates = new[]
        {
            @"C:\Program Files\7-Zip\7za.exe",
            @"C:\Program Files (x86)\7-Zip\7za.exe",
        };
        foreach (var c in candidates)
        {
            if (File.Exists(c))
            {
                return c;
            }
        }

        return null;
    }
}
