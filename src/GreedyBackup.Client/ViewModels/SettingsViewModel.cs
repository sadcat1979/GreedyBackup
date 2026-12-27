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

    public string Channel => IpcConstants.PipeName;
    public string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "GreedyBackup");
    public string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
    public string ConnectionText => Loc.Instance[IsConnected ? "Service_Connected" : "Service_Disconnected"];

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
        ServiceManagement.RefreshLocalization();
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
