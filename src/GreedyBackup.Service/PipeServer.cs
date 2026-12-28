using ILogger = Serilog.ILogger;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;
using GreedyBackup.ServiceManagement;
using Serilog;

namespace GreedyBackup.Service;

/// <summary>
/// Named Pipe server with an ACL: LocalSystem, Administrators, the local GreedyBackupUsers group
/// and its direct members (by their own SID) may connect; everyone else is rejected by the OS.
/// The ACL is refreshed when the group membership changes.
/// </summary>
public sealed class PipeServer
{
    private readonly IBackupServiceApi _api;
    private readonly string _pipeName;
    private readonly bool _useAcl;
    private readonly string _usersGroupName;
    private readonly Func<string, IReadOnlyList<SecurityIdentifier>> _groupMemberProvider;
    private readonly TimeSpan _aclRefreshInterval;
    private readonly object _waitGate = new();
    private CancellationTokenSource? _waitCts;
    private readonly ILogger _log = Log.ForContext<PipeServer>();

    public PipeServer(
        IBackupServiceApi api,
        string pipeName = IpcConstants.PipeName,
        bool useAcl = true,
        string usersGroupName = IpcConstants.UsersGroupName,
        Func<string, IReadOnlyList<SecurityIdentifier>>? groupMemberProvider = null,
        TimeSpan? aclRefreshInterval = null)
    {
        _api = api;
        _pipeName = pipeName;
        _useAcl = useAcl;
        _usersGroupName = usersGroupName;
        _groupMemberProvider = groupMemberProvider ?? LocalGroupMembership.GetMemberSids;
        _aclRefreshInterval = aclRefreshInterval ?? TimeSpan.FromSeconds(1);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        using var watchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watchTask = _useAcl ? WatchGroupMembershipAsync(watchCts.Token) : Task.CompletedTask;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var security = _useAcl ? BuildPipeSecurity() : null;
                NamedPipeServerStream? pipe = null;
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                lock (_waitGate)
                {
                    _waitCts = waitCts;
                }

                try
                {
                    pipe = security is null
                        ? new NamedPipeServerStream(
                            _pipeName,
                            PipeDirection.InOut,
                            NamedPipeServerStream.MaxAllowedServerInstances,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous)
                        : NamedPipeServerStreamAcl.Create(
                            _pipeName,
                            PipeDirection.InOut,
                            NamedPipeServerStream.MaxAllowedServerInstances,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous,
                            inBufferSize: 0,
                            outBufferSize: 0,
                            pipeSecurity: security);

                    await pipe.WaitForConnectionAsync(waitCts.Token).ConfigureAwait(false);
                    var accepted = pipe;
                    pipe = null; // ownership transferred to the handler
                    _ = Task.Run(() => HandleClientAsync(accepted, ct), CancellationToken.None);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Group membership changed while waiting: recreate the listener with a fresh ACL.
                    pipe?.Dispose();
                }
                catch (OperationCanceledException)
                {
                    pipe?.Dispose();
                    break;
                }
                catch (Exception ex)
                {
                    _log.Error(ex, "Pipe server loop error.");
                    pipe?.Dispose();
                    try
                    {
                        await Task.Delay(500, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
                finally
                {
                    lock (_waitGate)
                    {
                        if (ReferenceEquals(_waitCts, waitCts))
                        {
                            _waitCts = null;
                        }
                    }
                }
            }
        }
        finally
        {
            watchCts.Cancel();
            try
            {
                await watchTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Normal watcher shutdown.
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "Pipe ACL watcher stopped with an error.");
            }
        }
    }

    private async Task WatchGroupMembershipAsync(CancellationToken ct)
    {
        var previous = GetMemberSignature();
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(_aclRefreshInterval, ct).ConfigureAwait(false);
            var current = GetMemberSignature();
            if (string.Equals(previous, current, StringComparison.Ordinal))
            {
                continue;
            }

            previous = current;
            _log.Information("Membership of {Group} changed; refreshing the named pipe ACL.", _usersGroupName);
            lock (_waitGate)
            {
                try
                {
                    _waitCts?.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // The waiting loop has already moved on and will rebuild the ACL itself.
                }
            }
        }
    }

    private string GetMemberSignature()
    {
        try
        {
            return string.Join(
                ";",
                GetMemberSids()
                    .Select(sid => sid.Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(value => value, StringComparer.Ordinal));
        }
        catch
        {
            return string.Empty;
        }
    }

    private IReadOnlyList<SecurityIdentifier> GetMemberSids()
    {
        try
        {
            return _groupMemberProvider(_usersGroupName) ?? Array.Empty<SecurityIdentifier>();
        }
        catch
        {
            return Array.Empty<SecurityIdentifier>();
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using (pipe)
        {
            try
            {
                while (pipe.IsConnected && !ct.IsCancellationRequested)
                {
                    var request = await PipeProtocol.ReadFrameAsync<IpcRequest>(pipe, ct).ConfigureAwait(false);
                    if (request is null)
                    {
                        break;
                    }

                    var response = await DispatchAsync(request, ct).ConfigureAwait(false);
                    await PipeProtocol.WriteFrameAsync(pipe, response, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Service is stopping.
            }
            catch (IOException)
            {
                // Client disconnected.
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Unhandled error while serving a pipe client.");
            }
        }
    }

    private async Task<IpcResponse> DispatchAsync(IpcRequest request, CancellationToken ct)
    {
        try
        {
            object? result;
            switch (request.Method)
            {
                case "GetJobs":
                    result = await _api.GetJobsAsync(ct).ConfigureAwait(false);
                    break;
                case "SaveJob":
                    result = await _api.SaveJobAsync(Arg<JobDto>(request, 0), ct).ConfigureAwait(false);
                    break;
                case "DeleteJob":
                    await _api.DeleteJobAsync(ArgString(request, 0), ct).ConfigureAwait(false);
                    result = null;
                    break;
                case "GetStorages":
                    result = await _api.GetStoragesAsync(ct).ConfigureAwait(false);
                    break;
                case "SaveStorage":
                    result = await _api.SaveStorageAsync(Arg<StorageTargetDto>(request, 0), ct).ConfigureAwait(false);
                    break;
                case "DeleteStorage":
                    await _api.DeleteStorageAsync(ArgString(request, 0), ct).ConfigureAwait(false);
                    result = null;
                    break;
                case "GetSettings":
                    result = await _api.GetSettingsAsync(ct).ConfigureAwait(false);
                    break;
                case "SetWorkDirectory":
                    result = await _api.SetWorkDirectoryAsync(ArgNullableString(request, 0), ct).ConfigureAwait(false);
                    break;
                case "StartJob":
                    await _api.StartJobAsync(ArgString(request, 0), ct).ConfigureAwait(false);
                    result = null;
                    break;
                case "CancelJob":
                    await _api.CancelJobAsync(ArgString(request, 0), ct).ConfigureAwait(false);
                    result = null;
                    break;
                case "GetStatuses":
                    result = await _api.GetStatusesAsync(ct).ConfigureAwait(false);
                    break;
                case "GetJobStatus":
                    result = await _api.GetJobStatusAsync(ArgString(request, 0), ct).ConfigureAwait(false);
                    break;
                case "GetBackupPoints":
                    result = await _api.GetBackupPointsAsync(ArgString(request, 0), ct).ConfigureAwait(false);
                    break;
                case "GetManifest":
                    result = await _api.GetManifestAsync(ArgString(request, 0), ct).ConfigureAwait(false);
                    break;
                case "VerifyArchive":
                    await _api.VerifyArchiveAsync(ArgString(request, 0), ct).ConfigureAwait(false);
                    result = null;
                    break;
                case "GetLogs":
                    result = await _api.GetLogsAsync(
                        ArgInt(request, 0),
                        ArgInt(request, 1),
                        ArgNullableString(request, 2),
                        ArgNullableString(request, 3),
                        ct).ConfigureAwait(false);
                    break;
                case "ClearLogs":
                    await _api.ClearLogsAsync(ct).ConfigureAwait(false);
                    result = null;
                    break;
                case "TestStorage":
                    result = await _api.TestStorageAsync(
                        Arg<StorageTargetDto>(request, 0),
                        ArgNullableString(request, 1),
                        ArgNullableString(request, 2),
                        ct).ConfigureAwait(false);
                    break;
                case "SetArchivePassword":
                    await _api.SetArchivePasswordAsync(ArgString(request, 0), ArgNullableString(request, 1), ct).ConfigureAwait(false);
                    result = null;
                    break;
                case "SetStoragePassword":
                    await _api.SetStoragePasswordAsync(ArgString(request, 0), ArgNullableString(request, 1), ct).ConfigureAwait(false);
                    result = null;
                    break;
                case "GetRestoreFiles":
                    result = await _api.GetRestoreFilesAsync(ArgString(request, 0), ArgString(request, 1), ct).ConfigureAwait(false);
                    break;
                case "StartRestore":
                    await _api.StartRestoreAsync(Arg<RestoreRequestDto>(request, 0), ct).ConfigureAwait(false);
                    result = null;
                    break;
                case "GetRestoreProgress":
                    result = await _api.GetRestoreProgressAsync(ArgString(request, 0), ct).ConfigureAwait(false);
                    break;
                default:
                    throw new ServiceException($"Unknown method '{request.Method}'.");
            }

            return new IpcResponse
            {
                Ok = true,
                Result = result is null
                    ? null
                    : JsonSerializer.SerializeToElement(result, result.GetType(), PipeProtocol.Json),
            };
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "RPC '{Method}' failed.", request.Method);
            return new IpcResponse { Ok = false, Error = ex.Message, ErrorType = ex.GetType().Name };
        }
    }

    private static T Arg<T>(IpcRequest request, int index)
    {
        if (request.Args is null || request.Args.Length <= index || request.Args[index].ValueKind == JsonValueKind.Null)
        {
            throw new ServiceException($"Argument {index} is missing.");
        }
        return request.Args[index].Deserialize<T>(PipeProtocol.Json)
               ?? throw new ServiceException($"Argument {index} is null.");
    }

    private static string ArgString(IpcRequest request, int index)
        => ArgNullableString(request, index) ?? throw new ServiceException($"Argument {index} is missing.");

    private static string? ArgNullableString(IpcRequest request, int index)
    {
        if (request.Args is null || request.Args.Length <= index)
        {
            return null;
        }
        var element = request.Args[index];
        return element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => element.GetString(),
            _ => element.ToString(),
        };
    }

    private static int ArgInt(IpcRequest request, int index)
    {
        if (request.Args is null || request.Args.Length <= index)
        {
            return 0;
        }
        return request.Args[index].ValueKind == JsonValueKind.Number
            ? request.Args[index].GetInt32()
            : 0;
    }

    private PipeSecurity BuildPipeSecurity()
    {
        var security = new PipeSecurity();
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Allow(SecurityIdentifier sid, PipeAccessRights rights)
        {
            if (added.Add(sid.Value))
            {
                security.AddAccessRule(new PipeAccessRule(sid, rights, AccessControlType.Allow));
            }
        }

        Allow(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl);
        Allow(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl);

        var groupSid = TryGetGroupSid(_usersGroupName);
        if (groupSid is not null)
        {
            Allow(groupSid, PipeAccessRights.ReadWrite);
        }

        // Grant every direct group member access by its own SID. Windows does not refresh the
        // logon token when a user is added to a group, so the group ACE alone would keep the
        // client locked out until the next sign-in. The membership watcher refreshes this ACL.
        foreach (var memberSid in GetMemberSids())
        {
            Allow(memberSid, PipeAccessRights.ReadWrite);
        }

        return security;
    }

    private static SecurityIdentifier? TryGetGroupSid(string groupName)
    {
        try
        {
            var account = new NTAccount(groupName);
            return (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));
        }
        catch
        {
            // The group is created by the installer; without it only administrators may connect.
            return null;
        }
    }
}
