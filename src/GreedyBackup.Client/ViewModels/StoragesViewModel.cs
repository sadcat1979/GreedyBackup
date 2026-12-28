using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GreedyBackup.Client.Localization;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Client.ViewModels;

/// <summary>Row of the shared storages list.</summary>
public sealed class StorageItemViewModel : ObservableObject
{
    public StorageTargetDto Storage { get; }

    public StorageItemViewModel(StorageTargetDto storage) => Storage = storage;

    public string Name => Storage.Name;
    public string KindText => Loc.Instance[$"Kind_{Storage.Kind}"];
    public string Location => Storage.Location;
    public string PasswordText => Loc.Instance[Storage.HasPassword ? "Storage_PasswordStored" : "Storage_PasswordNotStored"];

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(PasswordText));
    }
}

/// <summary>Shared list of pre-created storage destinations used by backup jobs.</summary>
public sealed partial class StoragesViewModel : ObservableObject
{
    private readonly BackupServiceClient _client;
    private bool _refreshFailed;

    public ObservableCollection<StorageItemViewModel> Items { get; } = new();

    [ObservableProperty] private StorageItemViewModel? _selected;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool? _statusOk;

    /// <summary>Set by the main window: opens the storage editor, returns true on OK.</summary>
    public Func<StorageTargetViewModel, bool>? ShowEditor { get; set; }

    public StoragesViewModel(BackupServiceClient client) => _client = client;

    public bool HasSelection => Selected is not null;
    public bool ShowEmpty => Items.Count == 0 && !IsBusy;
    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);
    public bool NeedsRetry => _refreshFailed;
    public bool CanAdd => !IsBusy;
    public bool CanEdit => !IsBusy && Selected is not null;
    public bool CanDelete => !IsBusy && Selected is not null;
    public bool CanTest => !IsBusy && Selected is not null;

    partial void OnSelectedChanged(StorageItemViewModel? value) => NotifyCommands();
    partial void OnIsBusyChanged(bool value) => NotifyCommands();
    partial void OnStatusMessageChanged(string? value) => OnPropertyChanged(nameof(HasStatus));

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanTest));
    }

    public void RefreshLocalization()
    {
        foreach (var item in Items)
        {
            item.RefreshLocalization();
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }
        IsBusy = true;
        try
        {
            var selectedId = Selected?.Storage.Id;
            var storages = await _client.GetStoragesAsync();
            _refreshFailed = false;
            if (StatusOk == false)
            {
                // A previous connection error is no longer relevant after a successful refresh.
                StatusMessage = null;
                StatusOk = null;
            }
            Items.Clear();
            foreach (var storage in storages.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Items.Add(new StorageItemViewModel(storage));
            }
            Selected = Items.FirstOrDefault(i => i.Storage.Id == selectedId) ?? Items.FirstOrDefault();
            OnPropertyChanged(nameof(ShowEmpty));
        }
        catch (Exception ex)
        {
            _refreshFailed = true;
            StatusMessage = IsConnectionError(ex) ? Loc.Instance["Service_Disconnected"] : ex.Message;
            StatusOk = false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        if (IsBusy || ShowEditor is null)
        {
            return;
        }

        var storage = new StorageTargetDto
        {
            Id = Guid.NewGuid().ToString("N"),
            Kind = StorageKind.LocalFolder,
        };
        var vm = new StorageTargetViewModel(_client, storage, isNew: true);
        if (!ShowEditor(vm))
        {
            return;
        }
        await CommitAsync(vm);
    }

    [RelayCommand]
    private async Task EditAsync()
    {
        if (IsBusy || ShowEditor is null || Selected is null)
        {
            return;
        }

        var vm = new StorageTargetViewModel(_client, Selected.Storage, isNew: false);
        if (!ShowEditor(vm))
        {
            return;
        }
        await CommitAsync(vm);
    }

    private async Task CommitAsync(StorageTargetViewModel vm)
    {
        IsBusy = true;
        try
        {
            var saved = await _client.SaveStorageAsync(vm.BuildDto());
            if (!string.IsNullOrEmpty(vm.Password))
            {
                await _client.SetStoragePasswordAsync(saved.Id, vm.Password);
            }
            else if (vm.RemovePassword)
            {
                await _client.SetStoragePasswordAsync(saved.Id, null);
            }
            StatusMessage = Loc.Instance["Storage_Saved"];
            StatusOk = true;
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Loc.Instance["Storage_SaveFailed"], ex.Message);
            StatusOk = false;
        }
        finally
        {
            IsBusy = false;
        }
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (IsBusy || Selected is null)
        {
            return;
        }

        var name = Selected.Name;
        var answer = System.Windows.MessageBox.Show(
            string.Format(Loc.Instance["Storage_ConfirmDelete"], name),
            Loc.Instance["App_Title"],
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question);
        if (answer != System.Windows.MessageBoxResult.Yes)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _client.DeleteStorageAsync(Selected.Storage.Id);
            StatusMessage = Loc.Instance["Storage_Deleted"];
            StatusOk = true;
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Loc.Instance["Storage_DeleteFailed"], ex.Message);
            StatusOk = false;
        }
        finally
        {
            IsBusy = false;
        }
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task TestAsync()
    {
        if (IsBusy || Selected is null)
        {
            return;
        }

        var vm = new StorageTargetViewModel(_client, Selected.Storage, isNew: false);
        await vm.TestCommand.ExecuteAsync(null);
        StatusOk = vm.TestOk;
        StatusMessage = vm.TestMessage ?? vm.ValidationError;
    }

    private static bool IsConnectionError(Exception ex)
        => ex is ServiceException
           && (ex.Message.Contains("not running", StringComparison.OrdinalIgnoreCase)
               || ex.Message.Contains("Cannot connect", StringComparison.OrdinalIgnoreCase)
               || ex.Message.Contains("did not accept the connection", StringComparison.OrdinalIgnoreCase));
}
