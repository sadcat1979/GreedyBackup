using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GreedyBackup.Client.Localization;
using GreedyBackup.Client.Services;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;
using GreedyBackup.ServiceManagement;

namespace GreedyBackup.Client.ViewModels;

/// <summary>Root view model: job list with live status, navigation, log and settings.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly BackupServiceClient _client;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, JobRunState> _lastStates = new(StringComparer.OrdinalIgnoreCase);
    private int _tick;
    private bool _startupServiceChecked;
    private bool _statusIsServiceHint;

    public ObservableCollection<JobItemViewModel> Jobs { get; } = new();
    public LogsViewModel Logs { get; }
    public StoragesViewModel Storages { get; }
    public SettingsViewModel Settings { get; }
    public ServiceManagementViewModel ServiceManagement { get; }

    /// <summary>Set by the main window: opens the job editor, returns true when the job was saved.</summary>
    public Func<JobDto?, Task<bool>>? ShowJobEditor { get; set; }

    /// <summary>Set by the main window: opens the restore dialog for the job.</summary>
    public Action<string>? ShowRestore { get; set; }

    /// <summary>Raised when a job transitions into the Failed state (used for a tray balloon).</summary>
    public event Action<JobItemViewModel>? JobFailed;

    [ObservableProperty] private JobItemViewModel? _selectedJob;
    [ObservableProperty] private bool _isConnected = true;
    [ObservableProperty] private string? _connectionError;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isJobsSection = true;
    [ObservableProperty] private bool _isLogsSection;
    [ObservableProperty] private bool _isStoragesSection;
    [ObservableProperty] private bool _isSettingsSection;

    public MainViewModel(BackupServiceClient client, ClientSettings settings, IServiceManager? serviceManager = null)
    {
        _client = client;
        ServiceManagement = new ServiceManagementViewModel(serviceManager ?? ServiceManagerFactory.CreateDefault());
        Logs = new LogsViewModel(client);
        Storages = new StoragesViewModel(client);
        Settings = new SettingsViewModel(client, settings, ServiceManagement);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await OnTickAsync();

        Jobs.CollectionChanged += OnJobsChanged;
        Loc.Instance.LanguageChanged += OnLanguageChanged;
    }

    // ----- computed properties -----

    public bool IsJobsVisible => IsJobsSection;
    public bool IsLogsVisible => IsLogsSection;
    public bool IsStoragesVisible => IsStoragesSection;
    public bool IsSettingsVisible => IsSettingsSection;

    public bool HasJobs => Jobs.Count > 0;
    public bool ShowEmptyJobs => !HasJobs && !IsBusy && IsConnected;
    public bool IsDisconnected => !IsConnected;

    public string ConnectionStatusText => Loc.Instance[IsConnected ? "Service_Connected" : "Service_Disconnected"];
    public string ConnectionBannerText => string.IsNullOrEmpty(ConnectionError)
        ? Loc.Instance["Service_Hint"]
        : $"{Loc.Instance["Service_Hint"]}\n{ConnectionError}";

    public string StatusText => string.Format(Loc.Instance["Jobs_StatusBar"], Jobs.Count, Jobs.Count(j => j.IsRunning));
    public bool SelectedJobDetailsVisible => SelectedJob is not null;

    public bool CanCreate => IsConnected && !IsBusy;
    public bool CanEditSelected => IsConnected && !IsBusy && SelectedJob is not null;
    public bool CanRunSelected => IsConnected && !IsBusy && SelectedJob is not null && !SelectedJob.IsRunning;
    public bool CanCancelSelected => IsConnected && SelectedJob is not null && SelectedJob.CanCancel;
    public bool CanRestoreSelected => IsConnected && !IsBusy && SelectedJob is not null;
    public bool CanVerifySelected => IsConnected && !IsBusy && SelectedJob is not null;
    public bool CanDeleteSelected => IsConnected && !IsBusy && SelectedJob is not null;

    // ----- lifecycle -----

    public void Start()
    {
        _timer.Start();
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        await OfferServiceInstallIfMissingAsync();
        await RefreshAsync();
    }

    /// <summary>
    /// On the first start the client checks whether the Windows service exists at all. If it is
    /// missing, the user is offered to install it right away (elevation is requested via UAC).
    /// </summary>
    private async Task OfferServiceInstallIfMissingAsync()
    {
        if (_startupServiceChecked)
        {
            return;
        }
        _startupServiceChecked = true;
        ServiceManagement.RefreshStatus();
        ServiceManagement.RefreshAccess();
        if (!ServiceManagement.IsNotInstalled)
        {
            return;
        }

        if (!ServiceManagement.Layout.CanInstall)
        {
            SetStatusMessage(ServiceManagement.LayoutProblemText, serviceHint: true);
            MessageBox.Show(
                string.Format(Loc.Instance["Service_InstallUnavailable"], ServiceManagement.LayoutProblemText),
                Loc.Instance["Common_ErrorTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var accountKey = ServiceManagement.SelectedAccount == ServiceAccount.BackupService
            ? "Service_Account_BackupService"
            : "Service_Account_LocalSystem";
        var answer = MessageBox.Show(
            string.Format(Loc.Instance["Service_InstallOffer"], Loc.Instance[accountKey]),
            Loc.Instance["App_Title"],
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            SetStatusMessage(Loc.Instance["Service_InstallSkipped"], serviceHint: true);
            return;
        }

        await ServiceManagement.InstallServiceCommand.ExecuteAsync(null);
    }

    public void Stop() => _timer.Stop();

    public void Dispose()
    {
        _timer.Stop();
        Loc.Instance.LanguageChanged -= OnLanguageChanged;
    }

    private async Task OnTickAsync()
    {
        _tick++;
        if (IsBusy)
        {
            return;
        }
        ServiceManagement.RefreshStatus();
        if (!ServiceManagement.IsRunning)
        {
            MarkServiceUnavailable();
            return;
        }
        ClearStaleServiceStatus();
        await RefreshStatusesAsync();
        if (IsStoragesSection && Storages.NeedsRetry)
        {
            await Storages.RefreshAsync();
        }
        if (IsLogsSection && Logs.AutoRefresh && _tick % 3 == 0)
        {
            await Logs.RefreshAsync();
        }
    }

    // ----- property change hooks -----

    partial void OnSelectedJobChanged(JobItemViewModel? value)
    {
        OnPropertyChanged(nameof(SelectedJobDetailsVisible));
        UpdateCommandStates();
    }

    partial void OnIsConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsDisconnected));
        OnPropertyChanged(nameof(ShowEmptyJobs));
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(ConnectionBannerText));
    }

    partial void OnConnectionErrorChanged(string? value) => OnPropertyChanged(nameof(ConnectionBannerText));

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowEmptyJobs));
        UpdateCommandStates();
    }

    partial void OnIsJobsSectionChanged(bool value)
    {
        if (!value)
        {
            return;
        }
        IsLogsSection = false;
        IsStoragesSection = false;
        IsSettingsSection = false;
        OnPropertyChanged(nameof(IsJobsVisible));
        OnPropertyChanged(nameof(IsLogsVisible));
        OnPropertyChanged(nameof(IsStoragesVisible));
        OnPropertyChanged(nameof(IsSettingsVisible));
    }

    partial void OnIsLogsSectionChanged(bool value)
    {
        if (!value)
        {
            return;
        }
        IsJobsSection = false;
        IsStoragesSection = false;
        IsSettingsSection = false;
        OnPropertyChanged(nameof(IsJobsVisible));
        OnPropertyChanged(nameof(IsLogsVisible));
        OnPropertyChanged(nameof(IsStoragesVisible));
        OnPropertyChanged(nameof(IsSettingsVisible));
        _ = Logs.RefreshAsync();
    }

    partial void OnIsSettingsSectionChanged(bool value)
    {
        if (!value)
        {
            return;
        }
        IsJobsSection = false;
        IsLogsSection = false;
        IsStoragesSection = false;
        OnPropertyChanged(nameof(IsJobsVisible));
        OnPropertyChanged(nameof(IsLogsVisible));
        OnPropertyChanged(nameof(IsStoragesVisible));
        OnPropertyChanged(nameof(IsSettingsVisible));
        if (ServiceManagement.IsRunning)
        {
            _ = Settings.LoadServiceSettingsAsync();
        }
    }

    partial void OnIsStoragesSectionChanged(bool value)
    {
        if (!value)
        {
            return;
        }
        IsJobsSection = false;
        IsLogsSection = false;
        IsSettingsSection = false;
        OnPropertyChanged(nameof(IsJobsVisible));
        OnPropertyChanged(nameof(IsLogsVisible));
        OnPropertyChanged(nameof(IsStoragesVisible));
        OnPropertyChanged(nameof(IsSettingsVisible));
        _ = Storages.RefreshAsync();
    }

    private void OnJobsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasJobs));
        OnPropertyChanged(nameof(ShowEmptyJobs));
        OnPropertyChanged(nameof(StatusText));
        UpdateCommandStates();
    }

    private void OnLanguageChanged()
    {
        foreach (var job in Jobs)
        {
            job.RefreshLocalization();
        }
        Settings.RefreshLocalization();
        Storages.RefreshLocalization();
        if (!IsConnected && !ServiceManagement.IsRunning)
        {
            MarkServiceUnavailable();
        }
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(ConnectionBannerText));
        OnPropertyChanged(nameof(StatusText));
        UpdateCommandStates();
        if (IsLogsSection)
        {
            _ = Logs.ReloadAsync();
        }
        if (IsStoragesSection)
        {
            _ = Storages.RefreshAsync();
        }
    }

    private void UpdateCommandStates()
    {
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanEditSelected));
        OnPropertyChanged(nameof(CanRunSelected));
        OnPropertyChanged(nameof(CanCancelSelected));
        OnPropertyChanged(nameof(CanRestoreSelected));
        OnPropertyChanged(nameof(CanVerifySelected));
        OnPropertyChanged(nameof(CanDeleteSelected));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(SelectedJobDetailsVisible));
    }

    // ----- service calls -----

    [RelayCommand]
    private async Task RefreshAsync()
    {
        ServiceManagement.RefreshStatus();
        if (!ServiceManagement.IsRunning)
        {
            MarkServiceUnavailable();
            return;
        }
        ClearStaleServiceStatus();
        await LoadJobsAsync();
        await Storages.RefreshAsync();
        await RefreshStatusesAsync();
    }

    private void MarkServiceUnavailable()
    {
        var locationKey = ServiceManagement.State switch
        {
            WindowsServiceState.NotInstalled => "Service_State_NotInstalled_Error",
            WindowsServiceState.Stopped => "Service_State_Stopped_Error",
            WindowsServiceState.StartPending => "Service_State_StartPending_Error",
            WindowsServiceState.StopPending => "Service_State_StopPending_Error",
            WindowsServiceState.ContinuePending => "Service_State_ContinuePending_Error",
            WindowsServiceState.PausePending => "Service_State_PausePending_Error",
            WindowsServiceState.Paused => "Service_State_Paused_Error",
            _ => "Service_State_Unknown_Error",
        };
        var reason = Loc.Instance[locationKey];
        if (ServiceManagement.State == WindowsServiceState.Unknown
            && !string.IsNullOrWhiteSpace(ServiceManagement.StatusError))
        {
            reason = string.Format(Loc.Instance["Service_CheckFailed"], ServiceManagement.StatusError);
        }

        if (IsConnected)
        {
            IsConnected = false;
        }
        if (!string.Equals(ConnectionError, reason, StringComparison.Ordinal))
        {
            ConnectionError = reason;
        }
        Settings.SetConnected(false, reason);
        UpdateCommandStates();
    }

    /// <summary>
    /// The startup "service is not installed" hint (or a layout problem) must not stay in the
    /// status bar after the service has been installed/started from Settings.
    /// </summary>
    private void ClearStaleServiceStatus()
    {
        if (_statusIsServiceHint)
        {
            SetStatusMessage(null);
        }
    }

    private void SetStatusMessage(string? message, bool serviceHint = false)
    {
        _statusIsServiceHint = serviceHint;
        StatusMessage = message;
    }

    private async Task LoadJobsAsync()
    {
        try
        {
            var selectedId = SelectedJob?.Id;
            var jobs = await _client.GetJobsAsync();

            IsBusy = true;
            try
            {
                Jobs.Clear();
                foreach (var job in jobs.OrderBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Jobs.Add(new JobItemViewModel(job));
                }
                SelectedJob = Jobs.FirstOrDefault(j => j.Id == selectedId) ?? Jobs.FirstOrDefault();
                Logs.SetJobs(jobs);
            }
            finally
            {
                IsBusy = false;
            }

            if (!IsConnected)
            {
                IsConnected = true;
                ConnectionError = null;
                Settings.SetConnected(true, null);
            }
            UpdateCommandStates();
        }
        catch (Exception ex)
        {
            HandleConnectionError(ex);
        }
    }

    private async Task RefreshStatusesAsync()
    {
        try
        {
            var statuses = await _client.GetStatusesAsync();
            var map = statuses.ToDictionary(s => s.JobId, StringComparer.OrdinalIgnoreCase);
            foreach (var item in Jobs)
            {
                if (!map.TryGetValue(item.Id, out var status))
                {
                    continue;
                }

                item.ApplyStatus(status);

                var previous = _lastStates.TryGetValue(item.Id, out var prev) ? prev : (JobRunState?)null;
                if (status.State == JobRunState.Failed && previous is not null && previous != JobRunState.Failed)
                {
                    JobFailed?.Invoke(item);
                }
                _lastStates[item.Id] = status.State;
            }

            if (!IsConnected)
            {
                // Reconnected: reload job definitions in case they changed while we were offline.
                IsConnected = true;
                ConnectionError = null;
                Settings.SetConnected(true, null);
                await LoadJobsAsync();
            }
            UpdateCommandStates();
        }
        catch (Exception ex)
        {
            HandleConnectionError(ex);
        }
    }

    private void HandleConnectionError(Exception ex)
    {
        IsConnected = false;
        ConnectionError = ex is ServiceException ? ex.Message : ex.Message;
        Settings.SetConnected(false, ex.Message);
        UpdateCommandStates();
    }

    private void ShowError(Exception ex)
    {
        if (ex is ServiceException && IsConnected)
        {
            MessageBox.Show(ex.Message, Loc.Instance["Common_ErrorTitle"], MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        HandleConnectionError(ex);
        MessageBox.Show(
            $"{Loc.Instance["Service_Disconnected"]}: {ex.Message}",
            Loc.Instance["Common_ErrorTitle"],
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    // ----- commands -----

    [RelayCommand]
    private async Task NewJobAsync()
    {
        if (ShowJobEditor is null || !IsConnected)
        {
            return;
        }
        if (await ShowJobEditor(null))
        {
            await LoadJobsAsync();
            await RefreshStatusesAsync();
        }
    }

    [RelayCommand]
    private void OpenServiceSettings()
    {
        IsSettingsSection = true;
    }

    [RelayCommand]
    private async Task EditJobAsync()
    {
        if (ShowJobEditor is null || SelectedJob is null || !IsConnected)
        {
            return;
        }
        if (await ShowJobEditor(SelectedJob.Job))
        {
            await LoadJobsAsync();
            await RefreshStatusesAsync();
        }
    }

    [RelayCommand]
    private async Task DeleteJobAsync()
    {
        var job = SelectedJob;
        if (job is null || !IsConnected)
        {
            return;
        }

        var answer = MessageBox.Show(
            string.Format(Loc.Instance["Jobs_ConfirmDelete"], job.Name),
            Loc.Instance["App_Title"],
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            IsBusy = true;
            await _client.DeleteJobAsync(job.Id);
            Jobs.Remove(job);
            _lastStates.Remove(job.Id);
            SelectedJob = Jobs.FirstOrDefault();
            SetStatusMessage(Loc.Instance["Jobs_Deleted"]);
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RunJobAsync()
    {
        var job = SelectedJob;
        if (job is null || !IsConnected)
        {
            return;
        }
        try
        {
            await _client.StartJobAsync(job.Id);
            SetStatusMessage(Loc.Instance["Jobs_Started"]);
            await RefreshStatusesAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    [RelayCommand]
    private async Task CancelJobAsync()
    {
        var job = SelectedJob;
        if (job is null || !IsConnected)
        {
            return;
        }
        try
        {
            await _client.CancelJobAsync(job.Id);
            SetStatusMessage(Loc.Instance["Jobs_Cancelled"]);
            await RefreshStatusesAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    [RelayCommand]
    private void RestoreJob()
    {
        if (SelectedJob is null || !IsConnected)
        {
            return;
        }
        ShowRestore?.Invoke(SelectedJob.Id);
    }

    [RelayCommand]
    private async Task VerifyJobAsync()
    {
        var job = SelectedJob;
        if (job is null || !IsConnected)
        {
            return;
        }
        try
        {
            var points = await _client.GetBackupPointsAsync(job.Id);
            var point = points
                .Where(p => p.Status == "Completed" && !string.IsNullOrEmpty(p.ArchiveKey))
                .OrderByDescending(p => p.StartedUtc)
                .FirstOrDefault();
            if (point is null)
            {
                MessageBox.Show(
                    Loc.Instance["Jobs_VerifyNoPoint"],
                    Loc.Instance["App_Title"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            IsBusy = true;
            SetStatusMessage(Loc.Instance["Jobs_Verify"]);
            await _client.VerifyArchiveAsync(point.Id);
            SetStatusMessage($"{Loc.Instance["Jobs_VerifyOk"]} {Services.Format.DateTime(point.StartedUtc)}");
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
