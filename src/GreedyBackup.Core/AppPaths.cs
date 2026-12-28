namespace GreedyBackup.Core;

/// <summary>Well-known locations used by the service and client.</summary>
public static class AppPaths
{
    public const string ProductName = "GreedyBackup";

    public static string ProgramDataRoot { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductName);

    public static string DatabasePath => Path.Combine(ProgramDataRoot, "greedybackup.db");
    public static string LogsDirectory => Path.Combine(ProgramDataRoot, "Logs");
    public static string SecretsDirectory => Path.Combine(ProgramDataRoot, "Secrets");

    /// <summary>
    /// Default temporary directory: TEMP/TMP from the service account's environment,
    /// falling back to the OS temp path.
    /// </summary>
    public static string WorkDirectory
    {
        get
        {
            var temp = Environment.GetEnvironmentVariable("TEMP");
            if (string.IsNullOrWhiteSpace(temp))
            {
                temp = Environment.GetEnvironmentVariable("TMP");
            }
            if (string.IsNullOrWhiteSpace(temp))
            {
                temp = Path.GetTempPath();
            }
            try
            {
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(temp.Trim()));
            }
            catch
            {
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            }
        }
    }

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(ProgramDataRoot);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(WorkDirectory);
        Directory.CreateDirectory(SecretsDirectory);
    }
}
