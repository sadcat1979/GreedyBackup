using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GreedyBackup.Client.Localization;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Client.ViewModels;

/// <summary>Row of the targets list inside the job editor.</summary>
public sealed partial class StorageTargetItemViewModel : ObservableObject
{
    public StorageTargetDto Target { get; }

    [ObservableProperty] private string? _newPassword;
    [ObservableProperty] private bool _removePassword;

    public StorageTargetItemViewModel(StorageTargetDto target) => Target = target;

    public string Name => Target.Name;
    public string KindText => Loc.Instance[$"Kind_{Target.Kind}"];
    public string Location => Target.Location;
    public bool HasPassword => !string.IsNullOrEmpty(NewPassword) || (Target.HasPassword && !RemovePassword);
    public string PasswordText => Loc.Instance[HasPassword ? "Editor_PasswordYes" : "Editor_PasswordNo"];

    public void Apply(StorageTargetViewModel vm)
    {
        Target.Kind = vm.Kind;
        Target.Name = vm.Name.Trim();
        Target.Location = vm.Location.Trim();
        Target.Domain = string.IsNullOrWhiteSpace(vm.Domain) ? null : vm.Domain.Trim();
        Target.Username = string.IsNullOrWhiteSpace(vm.Username) ? null : vm.Username.Trim();
        Target.UsePassiveMode = vm.UsePassiveMode;
        Target.AllowSelfSignedCertificate = vm.AllowSelfSigned;
        Target.ThrottleKbps = Math.Max(0, vm.ThrottleKbps);
        Target.TimeoutSeconds = Math.Max(5, vm.TimeoutSeconds);
        Target.RetryCount = Math.Max(1, vm.RetryCount);

        if (!string.IsNullOrEmpty(vm.Password))
        {
            NewPassword = vm.Password;
            RemovePassword = false;
        }
        else if (vm.RemovePassword)
        {
            NewPassword = null;
            RemovePassword = true;
        }
        Refresh();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(Location));
        OnPropertyChanged(nameof(HasPassword));
        OnPropertyChanged(nameof(PasswordText));
    }

    partial void OnNewPasswordChanged(string? value)
    {
        OnPropertyChanged(nameof(HasPassword));
        OnPropertyChanged(nameof(PasswordText));
    }

    partial void OnRemovePasswordChanged(bool value)
    {
        OnPropertyChanged(nameof(HasPassword));
        OnPropertyChanged(nameof(PasswordText));
    }
}

/// <summary>Job editor: general settings, schedule, archive, storage targets, retention.</summary>
public sealed partial class JobEditorViewModel : ObservableObject
{
    private static readonly string[] TimeFormats = { "HH:mm", "H:mm" };

    private readonly BackupServiceClient _client;
    private readonly JobDto _source;
    private readonly bool _enabled;

    public bool IsNew { get; }
    public string JobId => _source.Id;
    public string Title => Loc.Instance[IsNew ? "Editor_TitleNew" : "Editor_TitleEdit"];

    public IReadOnlyList<OptionItem<BackupType>> TypeOptions { get; }
    public IReadOnlyList<OptionItem<VssMode>> VssOptions { get; }
    public IReadOnlyList<OptionItem<ScheduleKind>> ScheduleOptions { get; }
    public IReadOnlyList<OptionItem<int>> DictionaryOptions { get; }
    public IReadOnlyList<string> DriveRoots { get; }
    public ObservableCollection<DayOption> Days { get; } = new();
    public ObservableCollection<string> Sources { get; } = new();
    public ObservableCollection<StorageTargetItemViewModel> Targets { get; } = new();

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _includeMasks = string.Empty;
    [ObservableProperty] private string _excludeMasks = string.Empty;
    [ObservableProperty] private BackupType _type;
    [ObservableProperty] private VssMode _vssMode;
    [ObservableProperty] private int _fullEvery;
    [ObservableProperty] private ScheduleKind _scheduleKind;
    [ObservableProperty] private string _timeText = "02:00";
    [ObservableProperty] private string _driveRoot = "E:\\";
    [ObservableProperty] private int _compressionLevel = 5;
    [ObservableProperty] private int _dictionarySizeMb = 32;
    [ObservableProperty] private string _threadsText = "0";
    [ObservableProperty] private string _volumeSizeText = "0";
    [ObservableProperty] private bool _encryptNames;
    [ObservableProperty] private bool _verifyAfterBackup = true;
    [ObservableProperty] private bool _useSha256;
    [ObservableProperty] private bool _hasArchivePassword;
    [ObservableProperty] private bool _clearPassword;
    [ObservableProperty] private int _keepChains;
    [ObservableProperty] private int _keepDays;
    [ObservableProperty] private string? _selectedSource;
    [ObservableProperty] private StorageTargetItemViewModel? _selectedTarget;
    [ObservableProperty] private string? _validationError;
    [ObservableProperty] private string? _testMessage;
    [ObservableProperty] private bool? _testOk;
    [ObservableProperty] private bool _isSaving;

    /// <summary>New archive password typed by the user; sent to the service only when saving.</summary>
    public string NewPassword { get; set; } = string.Empty;

    /// <summary>Set by the editor window: opens the storage target dialog, returns true on OK.</summary>
    public Func<StorageTargetViewModel, bool>? ShowTargetDialog { get; set; }

    public event Action<bool>? RequestClose;

    public JobEditorViewModel(BackupServiceClient client, JobDto? source)
    {
        _client = client;
        IsNew = source is null;
        _source = source is null ? new JobDto { Id = Guid.NewGuid().ToString("N") } : Clone(source);
        _enabled = _source.Enabled;

        TypeOptions = new List<OptionItem<BackupType>>
        {
            new(BackupType.Full, Loc.Instance["Type_Full"]),
            new(BackupType.Incremental, Loc.Instance["Type_Incremental"]),
        };
        VssOptions = new List<OptionItem<VssMode>>
        {
            new(VssMode.Auto, Loc.Instance["Vss_Auto"]),
            new(VssMode.Always, Loc.Instance["Vss_Always"]),
            new(VssMode.Never, Loc.Instance["Vss_Never"]),
        };
        ScheduleOptions = new List<OptionItem<ScheduleKind>>
        {
            new(ScheduleKind.Daily, Loc.Instance["Schedule_Daily"]),
            new(ScheduleKind.Weekly, Loc.Instance["Schedule_Weekly"]),
            new(ScheduleKind.AtStartup, Loc.Instance["Schedule_AtStartup"]),
            new(ScheduleKind.OnDriveConnected, Loc.Instance["Schedule_OnDriveConnected"]),
        };
        DictionaryOptions = new[] { 16, 32, 64, 128, 256 }
            .Select(v => new OptionItem<int>(v, v.ToString(CultureInfo.InvariantCulture)))
            .ToList();
        DriveRoots = Enumerable.Range(2, 24).Select(i => $"{(char)('A' + i)}:\\").ToList();

        var schedule = _source.Schedule ?? new ScheduleDto();

        _name = _source.Name;
        _includeMasks = string.Join("; ", _source.IncludeMasks);
        _excludeMasks = string.Join("; ", _source.ExcludeMasks);
        _type = _source.Type;
        _vssMode = _source.VssMode;
        _fullEvery = _source.FullEveryIncrementals;
        _scheduleKind = schedule.Kind;
        _timeText = schedule.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
        _driveRoot = DriveRoots.Contains(schedule.DriveRoot ?? string.Empty) ? schedule.DriveRoot! : DriveRoots[0];
        _compressionLevel = Math.Clamp(_source.CompressionLevel, 0, 9);
        _dictionarySizeMb = DictionaryOptions.Any(o => o.Value == _source.DictionarySizeMb) ? _source.DictionarySizeMb : 32;
        _threadsText = _source.Threads.ToString(CultureInfo.InvariantCulture);
        _volumeSizeText = _source.VolumeSizeMb.ToString(CultureInfo.InvariantCulture);
        _encryptNames = _source.EncryptFileNames;
        _verifyAfterBackup = _source.VerifyAfterBackup;
        _useSha256 = _source.UseSha256;
        _hasArchivePassword = _source.HasArchivePassword;
        _keepChains = _source.KeepChains;
        _keepDays = _source.KeepDays;

        foreach (var src in _source.Sources)
        {
            Sources.Add(src);
        }
        foreach (var target in _source.Targets)
        {
            Targets.Add(new StorageTargetItemViewModel(target));
        }
        foreach (var day in new[]
                 {
                     DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
                     DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday,
                 })
        {
            Days.Add(new DayOption(day, schedule.Days.Contains(day)));
        }
    }

    // ----- computed properties -----

    public bool IsDailyOrWeekly => ScheduleKind is ScheduleKind.Daily or ScheduleKind.Weekly;
    public bool IsWeekly => ScheduleKind == ScheduleKind.Weekly;
    public bool IsDrive => ScheduleKind == ScheduleKind.OnDriveConnected;
    public bool HasSelectedSource => SelectedSource is not null;
    public bool HasSelectedTarget => SelectedTarget is not null;
    public bool TestMessageVisible => !string.IsNullOrEmpty(TestMessage);
    public bool ShowClearPassword => HasArchivePassword;
    public string PasswordStatus => Loc.Instance[ClearPassword ? "Editor_PasswordNotSet" : HasArchivePassword ? "Editor_PasswordSet" : "Editor_PasswordNotSet"];
    public bool ValidationVisible => !string.IsNullOrEmpty(ValidationError);
    public bool CanSave => !IsSaving;

    partial void OnIsSavingChanged(bool value) => OnPropertyChanged(nameof(CanSave));

    partial void OnScheduleKindChanged(ScheduleKind value)
    {
        OnPropertyChanged(nameof(IsDailyOrWeekly));
        OnPropertyChanged(nameof(IsWeekly));
        OnPropertyChanged(nameof(IsDrive));
    }

    partial void OnSelectedSourceChanged(string? value) => OnPropertyChanged(nameof(HasSelectedSource));
    partial void OnSelectedTargetChanged(StorageTargetItemViewModel? value) => OnPropertyChanged(nameof(HasSelectedTarget));

    partial void OnTestMessageChanged(string? value) => OnPropertyChanged(nameof(TestMessageVisible));

    partial void OnHasArchivePasswordChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowClearPassword));
        OnPropertyChanged(nameof(PasswordStatus));
    }

    partial void OnClearPasswordChanged(bool value) => OnPropertyChanged(nameof(PasswordStatus));
    partial void OnValidationErrorChanged(string? value) => OnPropertyChanged(nameof(ValidationVisible));

    // ----- sources -----

    [RelayCommand]
    private void AddFolder()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = Loc.Instance["Editor_AddFolder"],
            UseDescriptionForTitle = true,
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && !Sources.Contains(dialog.SelectedPath, StringComparer.OrdinalIgnoreCase))
        {
            Sources.Add(dialog.SelectedPath);
        }
    }

    [RelayCommand]
    private void AddFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.Instance["Editor_AddFile"],
            Multiselect = true,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() == true)
        {
            foreach (var file in dialog.FileNames)
            {
                if (!Sources.Contains(file, StringComparer.OrdinalIgnoreCase))
                {
                    Sources.Add(file);
                }
            }
        }
    }

    [RelayCommand]
    private void RemoveSource()
    {
        if (SelectedSource is null)
        {
            return;
        }
        var index = Sources.IndexOf(SelectedSource);
        Sources.Remove(SelectedSource);
        SelectedSource = Sources.Count == 0 ? null : Sources[Math.Min(index, Sources.Count - 1)];
    }

    // ----- targets -----

    [RelayCommand]
    private void AddTarget()
    {
        if (ShowTargetDialog is null)
        {
            return;
        }

        var target = new StorageTargetDto
        {
            Id = Guid.NewGuid().ToString("N"),
            Kind = StorageKind.LocalFolder,
            Name = Loc.Instance["Kind_LocalFolder"],
        };
        var vm = new StorageTargetViewModel(_client, JobId, target, isNew: true);
        if (!ShowTargetDialog(vm))
        {
            return;
        }

        var item = new StorageTargetItemViewModel(new StorageTargetDto { Id = target.Id });
        item.Apply(vm);
        Targets.Add(item);
        SelectedTarget = item;
        TestMessage = null;
    }

    [RelayCommand]
    private void EditTarget()
    {
        if (SelectedTarget is null || ShowTargetDialog is null)
        {
            return;
        }

        var vm = new StorageTargetViewModel(
            _client,
            JobId,
            SelectedTarget.Target,
            isNew: false,
            SelectedTarget.NewPassword,
            SelectedTarget.RemovePassword);
        if (ShowTargetDialog(vm))
        {
            SelectedTarget.Apply(vm);
            TestMessage = null;
        }
    }

    [RelayCommand]
    private void RemoveTarget()
    {
        if (SelectedTarget is null)
        {
            return;
        }
        var index = Targets.IndexOf(SelectedTarget);
        Targets.Remove(SelectedTarget);
        SelectedTarget = Targets.Count == 0 ? null : Targets[Math.Min(index, Targets.Count - 1)];
    }

    [RelayCommand]
    private async Task TestTargetAsync()
    {
        var item = SelectedTarget;
        if (item is null)
        {
            return;
        }

        TestMessage = Loc.Instance["Editor_TestRunning"];
        TestOk = null;
        var vm = new StorageTargetViewModel(
            _client,
            JobId,
            item.Target,
            isNew: false,
            item.NewPassword,
            item.RemovePassword);
        await vm.TestCommand.ExecuteAsync(null);
        TestOk = vm.TestOk;
        TestMessage = vm.TestMessage ?? vm.ValidationError;
    }

    // ----- save / cancel -----

    [RelayCommand]
    private async Task SaveAsync()
    {
        ValidationError = Validate();
        if (ValidationError is not null)
        {
            return;
        }

        IsSaving = true;
        try
        {
            var saved = await _client.SaveJobAsync(BuildDto());

            if (!string.IsNullOrEmpty(NewPassword))
            {
                await _client.SetArchivePasswordAsync(saved.Id, NewPassword);
            }
            else if (ClearPassword)
            {
                await _client.SetArchivePasswordAsync(saved.Id, null);
            }

            foreach (var item in Targets)
            {
                if (!string.IsNullOrEmpty(item.NewPassword))
                {
                    await _client.SetStoragePasswordAsync(saved.Id, item.Target.Id, item.NewPassword);
                }
                else if (item.RemovePassword)
                {
                    await _client.SetStoragePasswordAsync(saved.Id, item.Target.Id, null);
                }
            }

            RequestClose?.Invoke(true);
        }
        catch (Exception ex)
        {
            ValidationError = string.Format(Loc.Instance["Editor_SaveFailed"], ex.Message);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(false);

    private string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return Loc.Instance["Editor_ValidationName"];
        }
        if (Sources.Count == 0)
        {
            return Loc.Instance["Editor_ValidationSources"];
        }
        if (Targets.Count == 0)
        {
            return Loc.Instance["Editor_ValidationTargets"];
        }
        if (IsDailyOrWeekly && !TimeOnly.TryParseExact(TimeText.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return Loc.Instance["Editor_ValidationTime"];
        }
        if (IsWeekly && !Days.Any(d => d.IsChecked))
        {
            return Loc.Instance["Editor_ValidationDays"];
        }
        return null;
    }

    private JobDto BuildDto()
    {
        TimeOnly.TryParseExact(TimeText.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time);
        var schedule = new ScheduleDto
        {
            Kind = ScheduleKind,
            Time = time,
            Days = IsWeekly ? Days.Where(d => d.IsChecked).Select(d => d.Day).ToList() : new List<DayOfWeek>(),
            DriveRoot = IsDrive ? DriveRoot : null,
        };

        var dto = Clone(_source);
        dto.Id = _source.Id;
        dto.Name = Name.Trim();
        dto.Enabled = _enabled;
        dto.Sources = Sources.ToList();
        dto.IncludeMasks = SplitMasks(IncludeMasks);
        dto.ExcludeMasks = SplitMasks(ExcludeMasks);
        dto.Type = Type;
        dto.VssMode = VssMode;
        dto.Schedule = schedule;
        dto.Targets = Targets.Select(t =>
        {
            var copy = CloneTarget(t.Target);
            copy.HasPassword = t.HasPassword;
            return copy;
        }).ToList();
        dto.CompressionLevel = Math.Clamp(CompressionLevel, 0, 9);
        dto.Threads = Math.Max(0, ParseInt(ThreadsText));
        dto.DictionarySizeMb = DictionarySizeMb;
        dto.VolumeSizeMb = Math.Max(0, ParseInt(VolumeSizeText));
        dto.EncryptFileNames = EncryptNames;
        dto.VerifyAfterBackup = VerifyAfterBackup;
        dto.UseSha256 = UseSha256;
        dto.FullEveryIncrementals = Math.Max(0, FullEvery);
        dto.KeepChains = Math.Max(0, KeepChains);
        dto.KeepDays = Math.Max(0, KeepDays);
        return dto;
    }

    private static List<string> SplitMasks(string? text)
        => (text ?? string.Empty)
            .Split(new[] { ';', ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(m => m.Trim())
            .Where(m => m.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static int ParseInt(string? text)
        => int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static JobDto Clone(JobDto job)
        => JsonSerializer.Deserialize<JobDto>(JsonSerializer.Serialize(job, PipeProtocol.Json), PipeProtocol.Json)!;

    private static StorageTargetDto CloneTarget(StorageTargetDto target)
        => JsonSerializer.Deserialize<StorageTargetDto>(JsonSerializer.Serialize(target, PipeProtocol.Json), PipeProtocol.Json)!;
}
