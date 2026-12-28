using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GreedyBackup.Client.Localization;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Client.ViewModels;

/// <summary>Selectable row of the shared storage list inside the job editor.</summary>
public sealed partial class StorageSelectionItemViewModel : ObservableObject
{
    public StorageTargetDto Target { get; }

    [ObservableProperty] private bool _isSelected;

    public StorageSelectionItemViewModel(StorageTargetDto target, bool isSelected)
    {
        Target = target;
        _isSelected = isSelected;
    }

    public string Name => Target.Name;
    public string KindText => Loc.Instance[$"Kind_{Target.Kind}"];
    public string Location => Target.Location;
    public string Details => $"{KindText} · {Location}";

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(Details));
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
    public ObservableCollection<StorageSelectionItemViewModel> AvailableStorages { get; } = new();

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
    [ObservableProperty] private RetentionCombineMode _retentionCombineMode;
    [ObservableProperty] private string? _selectedSource;
    [ObservableProperty] private string? _validationError;
    [ObservableProperty] private bool _isSaving;

    public IReadOnlyList<OptionItem<RetentionCombineMode>> RetentionModeOptions { get; }

    /// <summary>New archive password typed by the user; sent to the service only when saving.</summary>
    public string NewPassword { get; set; } = string.Empty;

    public event Action<bool>? RequestClose;

    public JobEditorViewModel(
        BackupServiceClient client,
        JobDto? source,
        IReadOnlyList<StorageTargetDto>? availableStorages = null,
        IReadOnlyList<string>? existingJobNames = null)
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
        };
        RetentionModeOptions = new List<OptionItem<RetentionCombineMode>>
        {
            new(RetentionCombineMode.All, Loc.Instance["Retention_Mode_All"]),
            new(RetentionCombineMode.Any, Loc.Instance["Retention_Mode_Any"]),
        };
        DictionaryOptions = new[] { 16, 32, 64, 128, 256 }
            .Select(v => new OptionItem<int>(v, v.ToString(CultureInfo.InvariantCulture)))
            .ToList();
        DriveRoots = Enumerable.Range(2, 24).Select(i => $"{(char)('A' + i)}:\\").ToList();

        var schedule = _source.Schedule ?? new ScheduleDto();

        _name = IsNew
            ? SuggestDefaultName(Loc.Instance["Editor_DefaultNamePrefix"], existingJobNames ?? Array.Empty<string>())
            : _source.Name;
        _includeMasks = string.Join("; ", _source.IncludeMasks);
        _excludeMasks = string.Join("; ", _source.ExcludeMasks);
        _type = _source.Type;
        _vssMode = _source.VssMode;
        _fullEvery = _source.FullEveryIncrementals;
        _scheduleKind = schedule.Kind;
        if (_scheduleKind is not (ScheduleKind.Daily or ScheduleKind.Weekly))
        {
            // "At service startup" and "When a drive is connected" are no longer offered.
            _scheduleKind = ScheduleKind.Daily;
        }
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
        _retentionCombineMode = _source.RetentionCombineMode;

        foreach (var src in _source.Sources)
        {
            Sources.Add(src);
        }
        var selectedIds = _source.Targets.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var storage in availableStorages ?? Array.Empty<StorageTargetDto>())
        {
            AvailableStorages.Add(new StorageSelectionItemViewModel(storage, selectedIds.Contains(storage.Id)));
        }
        foreach (var legacy in _source.Targets.Where(t => !AvailableStorages.Any(s => s.Target.Id == t.Id)))
        {
            // Keep a legacy destination selectable even if it has not reached the shared list yet.
            AvailableStorages.Add(new StorageSelectionItemViewModel(legacy, true));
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
    public bool ShowFullEvery => Type == BackupType.Incremental;
    public bool HasAvailableStorages => AvailableStorages.Count > 0;
    public bool ShowNoStorages => !HasAvailableStorages;
    public bool HasSelectedSource => SelectedSource is not null;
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

    partial void OnTypeChanged(BackupType value) => OnPropertyChanged(nameof(ShowFullEvery));
    partial void OnSelectedSourceChanged(string? value) => OnPropertyChanged(nameof(HasSelectedSource));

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
    private void AddExcludeFolder()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = Loc.Instance["Editor_AddExcludeFolder"],
            UseDescriptionForTitle = true,
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }

        var folder = dialog.SelectedPath;
        if (SplitMasks(ExcludeMasks).Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }
        ExcludeMasks = string.IsNullOrWhiteSpace(ExcludeMasks)
            ? folder
            : ExcludeMasks.TrimEnd() + Environment.NewLine + folder;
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
        if (!AvailableStorages.Any(s => s.IsSelected))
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
        dto.Targets = AvailableStorages
            .Where(s => s.IsSelected)
            .Select(s => CloneTarget(s.Target))
            .ToList();
        dto.CompressionLevel = Math.Clamp(CompressionLevel, 0, 9);
        dto.Threads = Math.Max(0, ParseInt(ThreadsText));
        dto.DictionarySizeMb = DictionarySizeMb;
        dto.VolumeSizeMb = Math.Max(0, ParseInt(VolumeSizeText));
        dto.EncryptFileNames = EncryptNames;
        dto.VerifyAfterBackup = VerifyAfterBackup;
        dto.UseSha256 = UseSha256;
        dto.FullEveryIncrementals = Type == BackupType.Full ? 0 : Math.Max(0, FullEvery);
        dto.KeepChains = Math.Max(0, KeepChains);
        dto.KeepDays = Math.Max(0, KeepDays);
        dto.RetentionCombineMode = RetentionCombineMode;
        return dto;
    }

    /// <summary>First free name from "NewJob1", "NewJob2", ... (case-insensitive).</summary>
    public static string SuggestDefaultName(string prefix, IEnumerable<string> existingNames)
    {
        var names = existingNames.ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        for (var i = 1; i < int.MaxValue; i++)
        {
            var candidate = prefix + i.ToString(CultureInfo.InvariantCulture);
            if (!names.Contains(candidate))
            {
                return candidate;
            }
        }
        return prefix + Guid.NewGuid().ToString("N");
    }

    private static List<string> SplitMasks(string? text)
        => (text ?? string.Empty)
            .Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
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
