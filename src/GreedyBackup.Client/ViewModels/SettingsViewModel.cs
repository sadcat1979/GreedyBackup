using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GreedyBackup.Client.Localization;
using GreedyBackup.Client.Services;
using GreedyBackup.Contracts;

namespace GreedyBackup.Client.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly BackupServiceClient _client;
    private readonly ClientSettings _settings;

    public ObservableCollection<OptionItem<string>> LanguageOptions { get; } = new();
    public ServiceManagementViewModel ServiceManagement { get; }

    private string _language = "ru";

    /// <summary>Changing the language updates Loc (and therefore the whole UI) and persists the choice.</summary>
    public string Language
    {
        get => _language;
        set
        {
            if (value is null || _language == value)
            {
                return;
            }
            _language = value;
            OnPropertyChanged();
            _settings.Language = value;
            _settings.Save();
            Loc.Instance.SetLanguage(value);
        }
    }

    [ObservableProperty] private bool _minimizeToTray = true;
    [ObservableProperty] private bool _closeToTray = true;
    [ObservableProperty] private bool _isConnected = true;
    [ObservableProperty] private string? _connectionError;
    [ObservableProperty] private bool _isChecking;
    [ObservableProperty] private string _workDirectory = string.Empty;
    [ObservableProperty] private string _defaultWorkDirectory = string.Empty;
    [ObservableProperty] private string? _workDirectoryMessage;
    [ObservableProperty] private bool? _workDirectoryOk;
    [ObservableProperty] private bool _isSavingWorkDirectory;

    public string Channel => IpcConstants.PipeName;
    public string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "GreedyBackup");
    public string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
    public string ConnectionText => Loc.Instance[IsConnected ? "Service_Connected" : "Service_Disconnected"];
    public string DefaultWorkDirectoryText =>
        string.Format(Loc.Instance["Settings_WorkDirectoryDefault"], DefaultWorkDirectory);
    public bool HasWorkDirectoryMessage => !string.IsNullOrEmpty(WorkDirectoryMessage);
    public bool CanSaveWorkDirectory => !IsSavingWorkDirectory;

    public SettingsViewModel(BackupServiceClient client, ClientSettings settings, ServiceManagementViewModel serviceManagement)
    {
        _client = client;
        _settings = settings;
        ServiceManagement = serviceManagement;
        LanguageOptions.Add(new OptionItem<string>("ru", Loc.Instance["Language_Ru"]));
        LanguageOptions.Add(new OptionItem<string>("en", Loc.Instance["Language_En"]));

        // Initialise backing fields directly so that no change handlers fire during construction.
        _language = Loc.Instance.Language;
        _minimizeToTray = settings.MinimizeToTray;
        _closeToTray = settings.CloseToTray;
    }

    partial void OnMinimizeToTrayChanged(bool value)
    {
        _settings.MinimizeToTray = value;
        _settings.Save();
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        _settings.CloseToTray = value;
        _settings.Save();
    }

    partial void OnIsConnectedChanged(bool value) => OnPropertyChanged(nameof(ConnectionText));
    partial void OnDefaultWorkDirectoryChanged(string value) => OnPropertyChanged(nameof(DefaultWorkDirectoryText));
    partial void OnWorkDirectoryMessageChanged(string? value) => OnPropertyChanged(nameof(HasWorkDirectoryMessage));
    partial void OnIsSavingWorkDirectoryChanged(bool value) => OnPropertyChanged(nameof(CanSaveWorkDirectory));

    public void SetConnected(bool connected, string? error)
    {
        IsConnected = connected;
        ConnectionError = error;
    }

    public void RefreshLocalization()
    {
        var selected = _language;
        LanguageOptions.Clear();
        LanguageOptions.Add(new OptionItem<string>("ru", Loc.Instance["Language_Ru"]));
        LanguageOptions.Add(new OptionItem<string>("en", Loc.Instance["Language_En"]));
        _language = selected;
        OnPropertyChanged(nameof(Language));
        OnPropertyChanged(nameof(ConnectionText));
        OnPropertyChanged(nameof(DefaultWorkDirectoryText));
        ServiceManagement.RefreshLocalization();
    }

    /// <summary>Reads the temporary directory configured in the service.</summary>
    public async Task LoadServiceSettingsAsync()
    {
        try
        {
            var settings = await _client.GetSettingsAsync();
            WorkDirectory = settings.WorkDirectory;
            DefaultWorkDirectory = settings.DefaultWorkDirectory;
        }
        catch (Exception ex)
        {
            WorkDirectoryMessage = string.Format(Loc.Instance["Settings_WorkDirectoryLoadFailed"], ex.Message);
            WorkDirectoryOk = false;
        }
    }

    [RelayCommand]
    private void BrowseWorkDirectory()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = Loc.Instance["Settings_WorkDirectory"],
            UseDescriptionForTitle = true,
        };
        var initial = WorkDirectory;
        if (Directory.Exists(initial))
        {
            dialog.SelectedPath = initial;
        }
        else if (Directory.Exists(DefaultWorkDirectory))
        {
            dialog.SelectedPath = DefaultWorkDirectory;
        }
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            WorkDirectory = dialog.SelectedPath;
        }
    }

    [RelayCommand]
    private async Task SaveWorkDirectoryAsync()
    {
        IsSavingWorkDirectory = true;
        WorkDirectoryMessage = null;
        try
        {
            var settings = await _client.SetWorkDirectoryAsync(WorkDirectory);
            WorkDirectory = settings.WorkDirectory;
            DefaultWorkDirectory = settings.DefaultWorkDirectory;
            WorkDirectoryMessage = Loc.Instance["Settings_WorkDirectorySaved"];
            WorkDirectoryOk = true;
        }
        catch (Exception ex)
        {
            WorkDirectoryMessage = string.Format(Loc.Instance["Settings_WorkDirectorySaveFailed"], ex.Message);
            WorkDirectoryOk = false;
        }
        finally
        {
            IsSavingWorkDirectory = false;
        }
    }

    [RelayCommand]
    private async Task ResetWorkDirectoryAsync()
    {
        IsSavingWorkDirectory = true;
        WorkDirectoryMessage = null;
        try
        {
            var settings = await _client.SetWorkDirectoryAsync(null);
            WorkDirectory = settings.WorkDirectory;
            DefaultWorkDirectory = settings.DefaultWorkDirectory;
            WorkDirectoryMessage = Loc.Instance["Settings_WorkDirectorySaved"];
            WorkDirectoryOk = true;
        }
        catch (Exception ex)
        {
            WorkDirectoryMessage = string.Format(Loc.Instance["Settings_WorkDirectorySaveFailed"], ex.Message);
            WorkDirectoryOk = false;
        }
        finally
        {
            IsSavingWorkDirectory = false;
        }
    }

    [RelayCommand]
    private async Task CheckConnectionAsync()
    {
        IsChecking = true;
        try
        {
            if (!ServiceManagement.IsRunning)
            {
                ServiceManagement.RefreshStatus();
                if (!ServiceManagement.IsRunning)
                {
                    var reason = string.IsNullOrEmpty(ServiceManagement.StatusError)
                        ? ServiceManagement.StatusText
                        : ServiceManagement.StatusError!;
                    SetConnected(false, reason);
                    return;
                }
            }

            await _client.GetStatusesAsync();
            SetConnected(true, null);
            ServiceManagement.RefreshAccess();
            await LoadServiceSettingsAsync();
        }
        catch (Exception ex)
        {
            SetConnected(false, ex.Message);
        }
        finally
        {
            IsChecking = false;
        }
    }
}
