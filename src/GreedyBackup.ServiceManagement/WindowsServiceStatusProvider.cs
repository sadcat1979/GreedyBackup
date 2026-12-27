using System.ComponentModel;
using System.Runtime.InteropServices;

namespace GreedyBackup.ServiceManagement;

public interface IServiceStatusProvider
{
    ServiceStatus GetStatus(string serviceName);
}

/// <summary>
/// Reads the service state through the Service Control Manager. Querying status does not require
/// administrator rights, so the client can detect a missing or stopped service on startup.
/// </summary>
public sealed class WindowsServiceStatusProvider : IServiceStatusProvider
{
    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const int SC_STATUS_PROCESS_INFO = 0;
    private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;

    public ServiceStatus GetStatus(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
        {
            return new ServiceStatus(WindowsServiceState.Unknown, "Service name is empty.");
        }

        var scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            return new ServiceStatus(WindowsServiceState.Unknown, LastError());
        }

        try
        {
            var service = OpenService(scm, serviceName, SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero)
            {
                var code = Marshal.GetLastWin32Error();
                return code == ERROR_SERVICE_DOES_NOT_EXIST
                    ? new ServiceStatus(WindowsServiceState.NotInstalled)
                    : new ServiceStatus(WindowsServiceState.Unknown, new Win32Exception(code).Message);
            }

            try
            {
                var size = Marshal.SizeOf<ServiceStatusProcess>();
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (!QueryServiceStatusEx(service, SC_STATUS_PROCESS_INFO, buffer, size, out _))
                    {
                        return new ServiceStatus(WindowsServiceState.Unknown, LastError());
                    }

                    var data = Marshal.PtrToStructure<ServiceStatusProcess>(buffer);
                    return new ServiceStatus(MapState(data.dwCurrentState));
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static WindowsServiceState MapState(uint state) => state switch
    {
        1 => WindowsServiceState.Stopped,
        2 => WindowsServiceState.StartPending,
        3 => WindowsServiceState.StopPending,
        4 => WindowsServiceState.Running,
        5 => WindowsServiceState.ContinuePending,
        6 => WindowsServiceState.PausePending,
        7 => WindowsServiceState.Paused,
        _ => WindowsServiceState.Unknown,
    };

    private static string LastError()
    {
        var code = Marshal.GetLastWin32Error();
        return new Win32Exception(code).Message;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr scManager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(
        IntPtr service,
        int infoLevel,
        IntPtr buffer,
        int bufferSize,
        out int bytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr serviceControlObject);
}
