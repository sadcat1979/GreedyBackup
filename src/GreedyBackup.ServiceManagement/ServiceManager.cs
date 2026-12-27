using GreedyBackup.Contracts;

namespace GreedyBackup.ServiceManagement;

public interface IServiceManager
{
    ServiceLayout Layout { get; }
    ServiceStatus GetStatus();
    Task<ServiceOperationResult> InstallAsync(ServiceAccount account, CancellationToken cancellationToken = default);
    Task<ServiceOperationResult> StartAsync(CancellationToken cancellationToken = default);
    Task<ServiceOperationResult> StopAsync(CancellationToken cancellationToken = default);
    Task<ServiceOperationResult> UninstallAsync(CancellationToken cancellationToken = default);
    Task<ServiceOperationResult> AuthorizeCurrentUserAsync(CancellationToken cancellationToken = default);
}

public sealed class ServiceManager : IServiceManager
{
    private readonly IServiceStatusProvider _statusProvider;
    private readonly IServiceScriptRunner _scriptRunner;
    private readonly string _serviceName;
    private readonly string _usersGroupName;
    private readonly string _currentUser;

    public ServiceManager(
        IServiceStatusProvider statusProvider,
        IServiceScriptRunner scriptRunner,
        ServiceLayout layout,
        string currentUser,
        string serviceName = IpcConstants.ServiceName,
        string usersGroupName = IpcConstants.UsersGroupName)
    {
        _statusProvider = statusProvider;
        _scriptRunner = scriptRunner;
        Layout = layout;
        _currentUser = currentUser;
        _serviceName = serviceName;
        _usersGroupName = usersGroupName;
    }

    public ServiceLayout Layout { get; }

    public ServiceStatus GetStatus() => _statusProvider.GetStatus(_serviceName);

    public Task<ServiceOperationResult> InstallAsync(ServiceAccount account, CancellationToken cancellationToken = default)
    {
        if (!Layout.HasServiceExe)
        {
            return Task.FromResult(ServiceOperationResult.Failed(
                $"Service executable not found: {Layout.ServiceExePath}"));
        }
        if (!File.Exists(Layout.InstallScriptPath))
        {
            return Task.FromResult(ServiceOperationResult.Failed(
                $"Install script not found: {Layout.InstallScriptPath}"));
        }
        if (!File.Exists(Layout.CommonScriptPath))
        {
            return Task.FromResult(ServiceOperationResult.Failed(
                $"Common script not found: {Layout.CommonScriptPath}"));
        }

        return _scriptRunner.RunAsync(
            Layout.InstallScriptPath,
            new[]
            {
                "-ServiceExe", Layout.ServiceExePath,
                "-Account", account.ToScriptValue(),
                "-ClientUser", _currentUser,
                "-ServiceName", _serviceName,
            },
            cancellationToken);
    }

    public Task<ServiceOperationResult> StartAsync(CancellationToken cancellationToken = default)
        => RunControlAsync("Start", cancellationToken);

    public Task<ServiceOperationResult> StopAsync(CancellationToken cancellationToken = default)
        => RunControlAsync("Stop", cancellationToken);

    public Task<ServiceOperationResult> UninstallAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(Layout.UninstallScriptPath))
        {
            return Task.FromResult(ServiceOperationResult.Failed(
                $"Uninstall script not found: {Layout.UninstallScriptPath}"));
        }
        if (!File.Exists(Layout.CommonScriptPath))
        {
            return Task.FromResult(ServiceOperationResult.Failed(
                $"Common script not found: {Layout.CommonScriptPath}"));
        }

        return _scriptRunner.RunAsync(
            Layout.UninstallScriptPath,
            new[] { "-ServiceName", _serviceName },
            cancellationToken);
    }

    public Task<ServiceOperationResult> AuthorizeCurrentUserAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(Layout.GrantAccessScriptPath))
        {
            return Task.FromResult(ServiceOperationResult.Failed(
                $"Access script not found: {Layout.GrantAccessScriptPath}"));
        }
        if (!File.Exists(Layout.CommonScriptPath))
        {
            return Task.FromResult(ServiceOperationResult.Failed(
                $"Common script not found: {Layout.CommonScriptPath}"));
        }

        return _scriptRunner.RunAsync(
            Layout.GrantAccessScriptPath,
            new[]
            {
                "-GroupName", _usersGroupName,
                "-UserName", _currentUser,
            },
            cancellationToken);
    }

    private Task<ServiceOperationResult> RunControlAsync(string action, CancellationToken cancellationToken)
    {
        if (!File.Exists(Layout.ControlScriptPath))
        {
            return Task.FromResult(ServiceOperationResult.Failed(
                $"Service control script not found: {Layout.ControlScriptPath}"));
        }
        if (!File.Exists(Layout.CommonScriptPath))
        {
            return Task.FromResult(ServiceOperationResult.Failed(
                $"Common script not found: {Layout.CommonScriptPath}"));
        }

        return _scriptRunner.RunAsync(
            Layout.ControlScriptPath,
            new[]
            {
                "-Action", action,
                "-ServiceName", _serviceName,
            },
            cancellationToken);
    }
}

public static class ServiceManagerFactory
{
    public static ServiceManager CreateDefault()
    {
        var currentUser = $@"{Environment.UserDomainName}\{Environment.UserName}";
        return new ServiceManager(
            new WindowsServiceStatusProvider(),
            new ElevatedPowerShellScriptRunner(),
            ServiceLayout.Discover(),
            currentUser);
    }
}
