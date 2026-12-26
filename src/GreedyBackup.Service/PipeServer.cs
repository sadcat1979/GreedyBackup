using ILogger = Serilog.ILogger;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;
using Serilog;

namespace GreedyBackup.Service;

/// <summary>
/// Named Pipe server with an ACL: LocalSystem, Administrators and the local GreedyBackupUsers
/// group may connect; everyone else is rejected by the OS.
/// </summary>
public sealed class PipeServer
{
    private readonly IBackupServiceApi _api;
    private readonly string _pipeName;
    private readonly bool _useAcl;
    private readonly ILogger _log = Log.ForContext<PipeServer>();

    public PipeServer(IBackupServiceApi api, string pipeName = IpcConstants.PipeName, bool useAcl = true)
    {
        _api = api;
        _pipeName = pipeName;
        _useAcl = useAcl;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var security = _useAcl ? BuildPipeSecurity() : null;

        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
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

                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var accepted = pipe;
                pipe = null; // ownership transferred to the handler
                _ = Task.Run(() => HandleClientAsync(accepted, ct), CancellationToken.None);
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
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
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
                    await _api.SetStoragePasswordAsync(ArgString(request, 0), ArgString(request, 1), ArgNullableString(request, 2), ct).ConfigureAwait(false);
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

    private static PipeSecurity BuildPipeSecurity()
    {
        var security = new PipeSecurity();

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        if (TryGetGroupSid(IpcConstants.UsersGroupName, out var groupSid))
        {
            security.AddAccessRule(new PipeAccessRule(groupSid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        }

        return security;
    }

    private static bool TryGetGroupSid(string groupName, out SecurityIdentifier sid)
    {
        try
        {
            var account = new NTAccount(groupName);
            sid = (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));
            return true;
        }
        catch
        {
            // The group is created by the installer; without it only administrators may connect.
            sid = null!;
            return false;
        }
    }
}

