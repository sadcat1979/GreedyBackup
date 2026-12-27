namespace GreedyBackup.ServiceManagement;

public enum ServiceOperationStatus
{
    Success = 0,
    Cancelled = 1,
    Failed = 2,
}

public sealed record ServiceOperationResult(ServiceOperationStatus Status, string? ErrorMessage = null, int ExitCode = 0)
{
    public bool Succeeded => Status == ServiceOperationStatus.Success;
    public bool WasCancelled => Status == ServiceOperationStatus.Cancelled;

    public static ServiceOperationResult Success() => new(ServiceOperationStatus.Success);
    public static ServiceOperationResult Cancelled() => new(ServiceOperationStatus.Cancelled);
    public static ServiceOperationResult Failed(string message, int exitCode = 0)
        => new(ServiceOperationStatus.Failed, message, exitCode);
}
