using System.IO.Pipes;
using System.Text.Json;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Contracts;

/// <summary>
/// Client for the GreedyBackup service pipe. Opens a short-lived connection per call.
/// Used by the GUI and by tests; never requires administrator rights when the user
/// belongs to the GreedyBackupUsers group.
/// </summary>
public sealed class BackupServiceClient : IBackupServiceApi, IDisposable
{
    private readonly string _pipeName;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _callTimeout;

    public BackupServiceClient(string pipeName = IpcConstants.PipeName, TimeSpan? connectTimeout = null, TimeSpan? callTimeout = null)
    {
        _pipeName = pipeName;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
        // Long operations (verify, restore start) are asynchronous on the service side,
        // but keep a generous ceiling for slow disks.
        _callTimeout = callTimeout ?? TimeSpan.FromMinutes(2);
    }

    public Task<IReadOnlyList<JobDto>> GetJobsAsync(CancellationToken ct = default)
        => InvokeListAsync<JobDto>("GetJobs", ct);

    public Task<JobDto> SaveJobAsync(JobDto job, CancellationToken ct = default)
        => InvokeAsync<JobDto>("SaveJob", ct, job);

    public Task DeleteJobAsync(string jobId, CancellationToken ct = default)
        => InvokeVoidAsync("DeleteJob", ct, jobId);

    public Task<IReadOnlyList<StorageTargetDto>> GetStoragesAsync(CancellationToken ct = default)
        => InvokeListAsync<StorageTargetDto>("GetStorages", ct);

    public Task<StorageTargetDto> SaveStorageAsync(StorageTargetDto storage, CancellationToken ct = default)
        => InvokeAsync<StorageTargetDto>("SaveStorage", ct, storage);

    public Task DeleteStorageAsync(string storageId, CancellationToken ct = default)
        => InvokeVoidAsync("DeleteStorage", ct, storageId);

    public Task<ServiceSettingsDto> GetSettingsAsync(CancellationToken ct = default)
        => InvokeAsync<ServiceSettingsDto>("GetSettings", ct);

    public Task<ServiceSettingsDto> SetWorkDirectoryAsync(string? workDirectory, CancellationToken ct = default)
        => InvokeAsync<ServiceSettingsDto>("SetWorkDirectory", ct, workDirectory);

    public Task StartJobAsync(string jobId, CancellationToken ct = default)
        => InvokeVoidAsync("StartJob", ct, jobId);

    public Task CancelJobAsync(string jobId, CancellationToken ct = default)
        => InvokeVoidAsync("CancelJob", ct, jobId);

    public Task<IReadOnlyList<JobStatusDto>> GetStatusesAsync(CancellationToken ct = default)
        => InvokeListAsync<JobStatusDto>("GetStatuses", ct);

    public Task<JobStatusDto> GetJobStatusAsync(string jobId, CancellationToken ct = default)
        => InvokeAsync<JobStatusDto>("GetJobStatus", ct, jobId);

    public Task<IReadOnlyList<BackupPointDto>> GetBackupPointsAsync(string jobId, CancellationToken ct = default)
        => InvokeListAsync<BackupPointDto>("GetBackupPoints", ct, jobId);

    public Task<IReadOnlyList<ManifestEntryDto>> GetManifestAsync(string backupPointId, CancellationToken ct = default)
        => InvokeListAsync<ManifestEntryDto>("GetManifest", ct, backupPointId);

    public Task VerifyArchiveAsync(string backupPointId, CancellationToken ct = default)
        => InvokeVoidAsync("VerifyArchive", ct, backupPointId);

    public Task<IReadOnlyList<LogEntryDto>> GetLogsAsync(int skip, int take, string? level, string? jobId, CancellationToken ct = default)
        => InvokeListAsync<LogEntryDto>("GetLogs", ct, skip, take, level, jobId);

    public Task ClearLogsAsync(CancellationToken ct = default)
        => InvokeVoidAsync("ClearLogs", ct);

    public Task<TestConnectionResultDto> TestStorageAsync(StorageTargetDto target, string? storageId = null, string? password = null, CancellationToken ct = default)
        => InvokeAsync<TestConnectionResultDto>("TestStorage", ct, target, storageId, password);

    public Task SetArchivePasswordAsync(string jobId, string? password, CancellationToken ct = default)
        => InvokeVoidAsync("SetArchivePassword", ct, jobId, password);

    public Task SetStoragePasswordAsync(string storageId, string? password, CancellationToken ct = default)
        => InvokeVoidAsync("SetStoragePassword", ct, storageId, password);

    public Task<IReadOnlyList<ManifestEntryDto>> GetRestoreFilesAsync(string jobId, string backupPointId, CancellationToken ct = default)
        => InvokeListAsync<ManifestEntryDto>("GetRestoreFiles", ct, jobId, backupPointId);

    public Task StartRestoreAsync(RestoreRequestDto request, CancellationToken ct = default)
        => InvokeVoidAsync("StartRestore", ct, request);

    public Task<RestoreProgressDto> GetRestoreProgressAsync(string jobId, CancellationToken ct = default)
        => InvokeAsync<RestoreProgressDto>("GetRestoreProgress", ct, jobId);

    public void Dispose()
    {
        // Connections are per call; nothing to release.
    }

    private async Task<T> InvokeAsync<T>(string method, CancellationToken ct, params object?[] args)
    {
        var result = await InvokeRawAsync(method, args, ct).ConfigureAwait(false);
        if (result is null || result.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            throw new ServiceException($"Service returned no result for '{method}'.");
        }
        return result.Value.Deserialize<T>(PipeProtocol.Json)
               ?? throw new ServiceException($"Service returned an empty result for '{method}'.");
    }

    private async Task<IReadOnlyList<T>> InvokeListAsync<T>(string method, CancellationToken ct, params object?[] args)
    {
        var result = await InvokeRawAsync(method, args, ct).ConfigureAwait(false);
        if (result is null || result.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return Array.Empty<T>();
        }
        return result.Value.Deserialize<List<T>>(PipeProtocol.Json) ?? new List<T>();
    }

    private async Task InvokeVoidAsync(string method, CancellationToken ct, params object?[] args)
    {
        await InvokeRawAsync(method, args, ct).ConfigureAwait(false);
    }

    private async Task<JsonElement?> InvokeRawAsync(string method, object?[] args, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_callTimeout);

        await using var pipe = new NamedPipeClientStream(
            ".",
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        try
        {
            await pipe.ConnectAsync((int)_connectTimeout.TotalMilliseconds, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new ServiceException("The GreedyBackup service is not running or did not accept the connection.");
        }
        catch (IOException ex)
        {
            throw new ServiceException($"Cannot connect to the GreedyBackup service: {ex.Message}", ex);
        }

        var request = new IpcRequest
        {
            Method = method,
            Args = args.Length == 0
                ? null
                : args.Select(a => a is null
                    ? JsonSerializer.SerializeToElement<object?>(null, PipeProtocol.Json)
                    : JsonSerializer.SerializeToElement(a, a.GetType(), PipeProtocol.Json)).ToArray(),
        };

        await PipeProtocol.WriteFrameAsync(pipe, request, timeoutCts.Token).ConfigureAwait(false);

        var response = await PipeProtocol.ReadFrameAsync<IpcResponse>(pipe, timeoutCts.Token).ConfigureAwait(false)
                       ?? throw new ServiceException("The service closed the connection without a response.");

        if (!response.Ok)
        {
            throw new ServiceException(response.Error ?? "Unknown service error.");
        }
        return response.Result;
    }
}
