using System.IO;
using System.Windows;
using System.Windows.Threading;
using GreedyBackup.Client.Localization;
using GreedyBackup.Client.Services;
using GreedyBackup.Client.ViewModels;
using GreedyBackup.Contracts;

namespace GreedyBackup.Client;

public partial class App : Application
{
    private MainViewModel? _mainViewModel;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var settings = ClientSettings.Load();
        Loc.Instance.SetLanguage(string.IsNullOrEmpty(settings.Language) ? Loc.DetectSystemLanguage() : settings.Language);

        var client = new BackupServiceClient();
        _mainViewModel = new MainViewModel(client, settings);
        var window = new MainWindow(_mainViewModel, client);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainViewModel?.Dispose();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GreedyBackup");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "client-error.log"), $"{DateTimeOffset.Now:O} {e.Exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never mask the original error.
        }

        MessageBox.Show(
            e.Exception.Message,
            Loc.Instance["Common_ErrorTitle"],
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
