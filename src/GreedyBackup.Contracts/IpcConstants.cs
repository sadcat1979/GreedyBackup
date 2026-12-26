namespace GreedyBackup.Contracts;

/// <summary>Shared constants for the Named Pipe transport between client and service.</summary>
public static class IpcConstants
{
    public const string PipeName = "GreedyBackup";
    public const string ServiceName = "GreedyBackupService";
    public const string ServiceDisplayName = "GreedyBackup Service";
    public const string ServiceDescription = "GreedyBackup — scheduled file and folder backup service.";

    /// <summary>Maximum size of a single IPC frame payload (16 MiB).</summary>
    public const int MaxMessageBytes = 16 * 1024 * 1024;

    /// <summary>Local group allowed to connect to the pipe in addition to Administrators.</summary>
    public const string UsersGroupName = "GreedyBackupUsers";
}
