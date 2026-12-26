namespace GreedyBackup.Core;

/// <summary>Well-known locations used by the service and client.</summary>
public static class AppPaths
{
    public const string ProductName = "GreedyBackup";

    public static string ProgramDataRoot { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductName);

    public static string DatabasePath => Path.Combine(ProgramDataRoot, "greedybackup.db");
    public static string LogsDirectory => Path.Combine(ProgramDataRoot, "Logs");
    public static string WorkDirectory => Path.Combine(ProgramDataRoot, "Work");
    public static string SecretsDirectory => Path.Combine(ProgramDataRoot, "Secrets");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(ProgramDataRoot);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(WorkDirectory);
        Directory.CreateDirectory(SecretsDirectory);
    }
}
