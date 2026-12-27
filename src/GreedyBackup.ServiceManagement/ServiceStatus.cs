namespace GreedyBackup.ServiceManagement;

/// <summary>State of the GreedyBackup Windows service as reported by the Service Control Manager.</summary>
public enum WindowsServiceState
{
    Unknown = 0,
    NotInstalled = 1,
    Stopped = 2,
    StartPending = 3,
    StopPending = 4,
    Running = 5,
    ContinuePending = 6,
    PausePending = 7,
    Paused = 8,
}

/// <summary>Snapshot of the service state. <see cref="ErrorMessage"/> is set when the state cannot be determined.</summary>
public sealed record ServiceStatus(WindowsServiceState State, string? ErrorMessage = null)
{
    public bool IsInstalled => State is WindowsServiceState.Stopped
        or WindowsServiceState.StartPending
        or WindowsServiceState.StopPending
        or WindowsServiceState.Running
        or WindowsServiceState.ContinuePending
        or WindowsServiceState.PausePending
        or WindowsServiceState.Paused;

    public bool IsRunning => State == WindowsServiceState.Running;
    public bool IsStopped => State == WindowsServiceState.Stopped;
}

/// <summary>Account the service will run under when installed from the client.</summary>
public enum ServiceAccount
{
    LocalSystem = 0,
    BackupService = 1,
    WindowsUser = 2,
}

public enum ClientAccessState
{
    Unknown = 0,
    Authorized = 1,
    NotAuthorized = 2,
}

public static class ServiceAccounts
{
    /// <summary>Value passed to install-service.ps1 -Account.</summary>
    public static string ToScriptValue(this ServiceAccount account) => account switch
    {
        ServiceAccount.BackupService => "BackupService",
        ServiceAccount.WindowsUser => "WindowsUser",
        _ => "LocalSystem",
    };

    /// <summary>
    /// Virtual service accounts are always named NT SERVICE\&lt;ServiceName&gt;, where ServiceName
    /// is the SCM name of the service (not an arbitrary label).
    /// </summary>
    public static string VirtualAccountName(string serviceName) => $@"NT SERVICE\{serviceName}";
}
