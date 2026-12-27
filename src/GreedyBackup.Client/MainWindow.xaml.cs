using System.ComponentModel;
using System.Windows;
using GreedyBackup.Client.Localization;
using GreedyBackup.Client.ViewModels;
using GreedyBackup.Client.Views;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace GreedyBackup.Client;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly BackupServiceClient _client;
    private WinForms.NotifyIcon? _tray;
    private bool _reallyExit;
    private bool _minimizedHintShown;

    public MainWindow(MainViewModel vm, BackupServiceClient client)
    {
        InitializeComponent();
        _vm = vm;
        _client = client;
        DataContext = vm;

        vm.ShowJobEditor = OpenJobEditorAsync;
        vm.ShowRestore = OpenRestore;
        vm.Storages.ShowEditor = OpenStorageEditor;
        vm.JobFailed += OnJobFailed;

        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
        StateChanged += OnStateChanged;
        Loc.Instance.LanguageChanged += OnLanguageChanged;

        InitTray();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => _vm.Start();

    // ----- tray -----

    private void InitTray()
    {
        _tray = new WinForms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "GreedyBackup",
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowFromTray);
        UpdateTrayMenu();
    }

    private void UpdateTrayMenu()
    {
        if (_tray is null)
        {
            return;
        }

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(Loc.Instance["Tray_Open"], null, (_, _) => Dispatcher.Invoke(ShowFromTray));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(Loc.Instance["Tray_Exit"], null, (_, _) => Dispatcher.Invoke(ExitApplication));
        var old = _tray.ContextMenuStrip;
        _tray.ContextMenuStrip = menu;
        old?.Dispose();
    }

    private void OnLanguageChanged() => Dispatcher.Invoke(UpdateTrayMenu);

    private static Drawing.Icon LoadAppIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (resource is not null)
            {
                return new Drawing.Icon(resource.Stream);
            }
        }
        catch
        {
            // Fall through to the executable icon.
        }

        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var icon = Drawing.Icon.ExtractAssociatedIcon(exe);
                if (icon is not null)
                {
                    return icon;
                }
            }
        }
        catch
        {
            // Fall through to the system icon.
        }

        return Drawing.SystemIcons.Application;
    }

    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ExitApplication()
    {
        _reallyExit = true;
        Close();
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _vm.Settings.MinimizeToTray)
        {
            Hide();
            ShowTrayHint();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_reallyExit)
        {
            return;
        }

        if (_vm.Settings.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            ShowTrayHint();
        }
        else
        {
            _reallyExit = true;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Loc.Instance.LanguageChanged -= OnLanguageChanged;
        _vm.Stop();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        if (_reallyExit)
        {
            Application.Current.Shutdown();
        }
    }

    private void ShowTrayHint()
    {
        if (_minimizedHintShown || _tray is null)
        {
            return;
        }
        _minimizedHintShown = true;
        _tray.ShowBalloonTip(
            4000,
            Loc.Instance["Tray_MinimizedTitle"],
            Loc.Instance["Tray_MinimizedText"],
            WinForms.ToolTipIcon.Info);
    }

    private void OnJobFailed(JobItemViewModel job)
    {
        _tray?.ShowBalloonTip(
            6000,
            Loc.Instance["Tray_FailedTitle"],
            string.Format(Loc.Instance["Tray_FailedText"], job.Name),
            WinForms.ToolTipIcon.Error);
    }

    // ----- dialogs -----

    private async Task<bool> OpenJobEditorAsync(JobDto? job)
    {
        IReadOnlyList<StorageTargetDto> storages;
        try
        {
            storages = await _client.GetStoragesAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                string.Format(Loc.Instance["Editor_LoadStoragesFailed"], ex.Message),
                Loc.Instance["Common_ErrorTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        var vm = new JobEditorViewModel(
            _client,
            job,
            storages,
            _vm.Jobs.Select(j => j.Name).ToList());
        var window = new JobEditorWindow(vm) { Owner = this };
        return window.ShowDialog() == true;
    }

    private bool OpenStorageEditor(StorageTargetViewModel vm)
    {
        var window = new StorageTargetWindow(vm) { Owner = this };
        return window.ShowDialog() == true;
    }

    private void OpenRestore(string jobId)
    {
        var vm = new RestoreViewModel(_client, jobId);
        var window = new RestoreWindow(vm) { Owner = this };
        window.ShowDialog();
    }
}
