using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GreedyBackup.Client.Localization;
using GreedyBackup.ServiceManagement;

namespace GreedyBackup.Client.ViewModels;

/// <summary>Service lifecycle and client authorization, available from the client UI.</summary>
public sealed partial class ServiceManagementViewModel : ObservableObject
{
    private readonly IServiceManager _manager;
    private readonly IClientAccessInspector _accessInspector;

    public ObservableCollection<OptionItem<ServiceAccount>> AccountOptions { get; } = new();

    [ObservableProperty] private WindowsServiceState _state = WindowsServiceState.Unknown;
    [ObservableProperty] private string? _statusError;
    [ObservableProperty] private bool _isOperating;
    [ObservableProperty] private string? _operationMessage;
    [ObservableProperty] private string? _operationError;
    [ObservableProperty] private ClientAccessState _accessState = ClientAccessState.Unknown;
    [ObservableProperty] private ServiceAccount _selectedAccount = ServiceAccount.LocalSystem;

    public ServiceManagementViewModel(IServiceManager manager, IClientAccessInspector? accessInspector = null)
    {
        _manager = manager;
        _accessInspector = accessInspector ?? new ClientAccessInspector();
        RebuildAccountOptions();
        RefreshStatus();
        RefreshAccess();
    }

    public ServiceLayout Layout => _manager.Layout;

    public bool IsInstalled => State is WindowsServiceState.Stopped
        or WindowsServiceState.StartPending
        or WindowsServiceState.StopPending
        or WindowsServiceState.Running
        or WindowsServiceState.ContinuePending
        or WindowsServiceState.PausePending
        or WindowsServiceState.Paused;

    public bool IsNotInstalled => State == WindowsServiceState.NotInstalled;
    public bool IsRunning => State == WindowsServiceState.Running;
    public bool IsStopped => State == WindowsServiceState.Stopped;
    public bool IsBusyState => State is WindowsServiceState.StartPending
        or WindowsServiceState.StopPending
        or WindowsServiceState.ContinuePending
        or WindowsServiceState.PausePending;

    public bool CanInstall => IsNotInstalled && !IsOperating && Layout.CanInstall;
    public bool CanStart => IsStopped && !IsOperating && Layout.CanControl;
    public bool CanStop => (State is WindowsServiceState.Running
            or WindowsServiceState.Paused
            or WindowsServiceState.StartPending
            or WindowsServiceState.ContinuePending
            or WindowsServiceState.PausePending)
        && !IsOperating && Layout.CanControl;
    public bool CanUninstall => IsInstalled && State != WindowsServiceState.StopPending && !IsOperating && Layout.CanUninstall;
    public bool CanAuthorize => IsInstalled && !IsOperating
        && AccessState != ClientAccessState.Authorized && Layout.CanAuthorize;

    public bool HasLayoutProblem => !Layout.IsComplete;
    public string LayoutProblemText => HasLayoutProblem
        ? string.Format(Loc.Instance["Service_FilesMissing"], string.Join(", ", Layout.MissingFiles))
        : string.Empty;

    public string StatusText => Loc.Instance[State switch
    {
        WindowsServiceState.NotInstalled => "Service_State_NotInstalled",
        WindowsServiceState.Stopped => "Service_State_Stopped",
        WindowsServiceState.StartPending => "Service_State_StartPending",
        WindowsServiceState.StopPending => "Service_State_StopPending",
        WindowsServiceState.Running => "Service_State_Running",
        WindowsServiceState.ContinuePending => "Service_State_ContinuePending",
        WindowsServiceState.PausePending => "Service_State_PausePending",
        WindowsServiceState.Paused => "Service_State_Paused",
        _ => "Service_State_Unknown",
    }];

    public string AccessText => Loc.Instance[AccessState switch
    {
        ClientAccessState.Authorized => "Service_AccessGranted",
        ClientAccessState.NotAuthorized => "Service_AccessNotGranted",
        _ => "Service_AccessUnknown",
    }];

    public bool ShowAccessHint => IsInstalled && AccessState != ClientAccessState.Authorized;

    partial void OnStateChanged(WindowsServiceState value) => NotifyDerivedChanged();
    partial void OnIsOperatingChanged(bool value) => NotifyDerivedChanged();

    partial void OnAccessStateChanged(ClientAccessState value)
    {
        OnPropertyChanged(nameof(AccessText));
        OnPropertyChanged(nameof(ShowAccessHint));
        OnPropertyChanged(nameof(CanAuthorize));
    }

    private void RebuildAccountOptions()
    {
        var selected = SelectedAccount;
        AccountOptions.Clear();
        AccountOptions.Add(new OptionItem<ServiceAccount>(
            ServiceAccount.LocalSystem, Loc.Instance["Service_Account_LocalSystem"]));
        AccountOptions.Add(new OptionItem<ServiceAccount>(
            ServiceAccount.BackupService, Loc.Instance["Service_Account_BackupService"]));
        AccountOptions.Add(new OptionItem<ServiceAccount>(
            ServiceAccount.WindowsUser, Loc.Instance["Service_Account_WindowsUser"]));
        SelectedAccount = selected;
    }

    private void NotifyDerivedChanged()
    {
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(IsNotInstalled));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsStopped));
        OnPropertyChanged(nameof(IsBusyState));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanUninstall));
        OnPropertyChanged(nameof(CanAuthorize));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(AccessText));
        OnPropertyChanged(nameof(ShowAccessHint));
        OnPropertyChanged(nameof(LayoutProblemText));
        OnPropertyChanged(nameof(HasLayoutProblem));
    }

    /// <summary>Re-reads the SCM state without requiring administrator rights.</summary>
    public void RefreshStatus()
    {
        try
        {
            var status = _manager.GetStatus();
            StatusError = status.ErrorMessage;
            State = status.State;
            NotifyDerivedChanged();
        }
        catch (Exception ex)
        {
            StatusError = ex.Message;
            State = WindowsServiceState.Unknown;
        }
    }

    /// <summary>
    /// Re-checks whether the current logon token already contains the client group SID.
    /// After granting access for the first time this may stay "not authorized" until the next sign-in.
    /// </summary>
    public void RefreshAccess()
    {
        try
        {
            AccessState = _accessInspector.GetAccessState();
        }
        catch
        {
            AccessState = ClientAccessState.Unknown;
        }
    }

    public void RefreshLocalization()
    {
        RebuildAccountOptions();
        NotifyDerivedChanged();
    }

    [RelayCommand]
    private Task InstallServiceAsync()
    {
        if (!CanInstall)
        {
            return Task.CompletedTask;
        }
        var progressKey = SelectedAccount == ServiceAccount.WindowsUser
            ? "Service_InstallingWindowsUser"
            : "Service_Installing";
        return RunOperationAsync(
            progressKey,
            () => _manager.InstallAsync(SelectedAccount),
            "Service_InstallSuccess");
    }

    [RelayCommand]
    private Task StartServiceAsync()
    {
        if (!CanStart)
        {
            return Task.CompletedTask;
        }
        return RunOperationAsync(
            "Service_Starting",
            () => _manager.StartAsync(),
            "Service_StartSuccess");
    }

    [RelayCommand]
    private async Task StopServiceAsync()
    {
        if (!CanStop)
        {
            return;
        }
        var answer = MessageBox.Show(
            Loc.Instance["Service_ConfirmStop"],
            Loc.Instance["App_Title"],
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }
        await RunOperationAsync(
            "Service_Stopping",
            () => _manager.StopAsync(),
            "Service_StopSuccess");
    }

    [RelayCommand]
    private async Task UninstallServiceAsync()
    {
        if (!CanUninstall)
        {
            return;
        }
        var answer = MessageBox.Show(
            Loc.Instance["Service_ConfirmUninstall"],
            Loc.Instance["App_Title"],
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }
        await RunOperationAsync(
            "Service_Uninstalling",
            () => _manager.UninstallAsync(),
            "Service_UninstallSuccess");
    }

    [RelayCommand]
    private Task AuthorizeServiceAccessAsync()
    {
        if (!CanAuthorize)
        {
            return Task.CompletedTask;
        }
        return RunOperationAsync(
            "Service_Authorizing",
            () => _manager.AuthorizeCurrentUserAsync(),
            "Service_AuthorizeSuccess");
    }

    private async Task RunOperationAsync(string progressKey, Func<Task<ServiceOperationResult>> action, string successKey)
    {
        if (IsOperating)
        {
            return;
        }

        OperationError = null;
        OperationMessage = Loc.Instance[progressKey];
        IsOperating = true;
        try
        {
            var result = await action();
            switch (result.Status)
            {
                case ServiceOperationStatus.Success:
                    RefreshStatus();
                    RefreshAccess();
                    OperationMessage = Loc.Instance[successKey];
                    break;

                case ServiceOperationStatus.Cancelled:
                    OperationMessage = Loc.Instance["Service_OperationCancelled"];
                    break;

                default:
                    OperationMessage = null;
                    OperationError = result.ErrorMessage ?? Loc.Instance["Service_OperationFailed"];
                    MessageBox.Show(
                        OperationError,
                        Loc.Instance["Common_ErrorTitle"],
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    break;
            }
        }
        catch (Exception ex)
        {
            OperationMessage = null;
            OperationError = ex.Message;
            MessageBox.Show(
                OperationError,
                Loc.Instance["Common_ErrorTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            IsOperating = false;
            RefreshStatus();
            RefreshAccess();
        }
    }
}
