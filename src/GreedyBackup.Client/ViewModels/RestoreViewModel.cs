using System.Collections.ObjectModel;
using System.IO;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GreedyBackup.Client.Localization;
using GreedyBackup.Client.Services;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Client.ViewModels;

public sealed class BackupPointItemViewModel
{
    public BackupPointDto Point { get; }

    public BackupPointItemViewModel(BackupPointDto point) => Point = point;

    public string DateText => Format.DateTime(Point.StartedUtc);
    public string TypeText => Loc.Instance[Point.Type == BackupType.Full ? "Restore_PointTypeFull" : "Restore_PointTypeIncremental"];
    public string FilesText => Point.FileCount.ToString();
    public string SizeText => Format.Size(Point.ArchiveSize);
    public string StatusText => Loc.Instance["Restore_PointStatusCompleted"];
    public bool HasArchive => !string.IsNullOrEmpty(Point.ArchiveKey);
    public string Summary => $"{DateText} · {TypeText} · {string.Format(Loc.Instance["Restore_FilesCount"], Point.FileCount)}";
}

public sealed partial class RestoreFileItemViewModel : ObservableObject
{
    public ManifestEntryDto Entry { get; }

    [ObservableProperty] private bool _isSelected = true;

    public RestoreFileItemViewModel(ManifestEntryDto entry) => Entry = entry;

    public string Path => Entry.Path;
    public string SizeText => Format.Size(Entry.Size);
    public string DateText => Format.DateTime(Entry.LastWriteUtc);
}

/// <summary>Restore dialog: pick a job and a point in time, choose files, target and conflict policy.</summary>
public sealed partial class RestoreViewModel : ObservableObject
{
    private readonly BackupServiceClient _client;
    private readonly string? _preselectJobId;
    private List<RestoreFileItemViewModel> _allFiles = new();
    private volatile bool _stopPolling;

    public ObservableCollection<JobDto> Jobs { get; } = new();
    public ObservableCollection<BackupPointItemViewModel> Points { get; } = new();
    public ObservableCollection<RestoreFileItemViewModel> Files { get; } = new();
    public IReadOnlyList<OptionItem<ConflictPolicy>> ConflictOptions { get; }

    [ObservableProperty] private JobDto? _selectedJob;
    [ObservableProperty] private BackupPointItemViewModel? _selectedPoint;
    [ObservableProperty] private string _filterText = string.Empty;
    [ObservableProperty] private string _targetDirectory = string.Empty;
    [ObservableProperty] private bool _restoreToOriginal;
    [ObservableProperty] private ConflictPolicy _conflictPolicy = ConflictPolicy.Rename;
    [ObservableProperty] private bool _isLoadingPoints;
    [ObservableProperty] private bool _isLoadingFiles;
    [ObservableProperty] private bool _isRestoring;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string? _stageText;
    [ObservableProperty] private string? _currentFile;
    [ObservableProperty] private string? _resultMessage;
    [ObservableProperty] private bool _resultIsError;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string _selectionSummary = string.Empty;

    public RestoreViewModel(BackupServiceClient client, string? preselectJobId)
    {
        _client = client;
        _preselectJobId = preselectJobId;
        ConflictOptions = new List<OptionItem<ConflictPolicy>>
        {
            new(ConflictPolicy.Overwrite, Loc.Instance["Conflict_Overwrite"]),
            new(ConflictPolicy.Skip, Loc.Instance["Conflict_Skip"]),
            new(ConflictPolicy.Rename, Loc.Instance["Conflict_Rename"]),
        };
        Points.CollectionChanged += OnPointsChanged;
    }

    public bool HasPoints => Points.Count > 0;
    public bool NoPoints => !IsLoadingPoints && Points.Count == 0 && SelectedJob is not null && string.IsNullOrEmpty(ErrorMessage);
    public bool FilesVisible => SelectedPoint is not null;
    public bool CanStart => !IsRestoring && SelectedPoint is not null;
    public bool CanEditOptions => !IsRestoring;
    public bool TargetEnabled => !RestoreToOriginal && !IsRestoring;
    public bool ResultMessageVisible => !string.IsNullOrEmpty(ResultMessage);
    public bool ErrorMessageVisible => !string.IsNullOrEmpty(ErrorMessage);

    private void OnPointsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasPoints));
        OnPropertyChanged(nameof(NoPoints));
    }

    partial void OnSelectedJobChanged(JobDto? value) => _ = LoadPointsAsync();

    partial void OnSelectedPointChanged(BackupPointItemViewModel? value)
    {
        OnPropertyChanged(nameof(FilesVisible));
        OnPropertyChanged(nameof(CanStart));
        _ = LoadFilesAsync();
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();
    partial void OnIsRestoringChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanEditOptions));
        OnPropertyChanged(nameof(TargetEnabled));
    }

    partial void OnRestoreToOriginalChanged(bool value) => OnPropertyChanged(nameof(TargetEnabled));
    partial void OnResultMessageChanged(string? value) => OnPropertyChanged(nameof(ResultMessageVisible));
    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(ErrorMessageVisible));
        OnPropertyChanged(nameof(NoPoints));
    }

    public async Task LoadAsync()
    {
        try
        {
            var jobs = await _client.GetJobsAsync();
            Jobs.Clear();
            foreach (var job in jobs.OrderBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Jobs.Add(job);
            }
            SelectedJob = Jobs.FirstOrDefault(j => j.Id == _preselectJobId) ?? Jobs.FirstOrDefault();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private async Task LoadPointsAsync()
    {
        Points.Clear();
        SelectedPoint = null;
        _allFiles = new List<RestoreFileItemViewModel>();
        Files.Clear();
        UpdateSelectionSummary();
        ErrorMessage = null;
        ResultMessage = null;
        OnPropertyChanged(nameof(FilesVisible));

        var job = SelectedJob;
        if (job is null)
        {
            OnPropertyChanged(nameof(HasPoints));
            OnPropertyChanged(nameof(NoPoints));
            return;
        }

        IsLoadingPoints = true;
        OnPropertyChanged(nameof(NoPoints));
        try
        {
            var points = await _client.GetBackupPointsAsync(job.Id);
            if (!ReferenceEquals(SelectedJob, job))
            {
                return;
            }
            foreach (var point in points.Where(p => p.Status == "Completed").OrderByDescending(p => p.StartedUtc))
            {
                Points.Add(new BackupPointItemViewModel(point));
            }
            SelectedPoint = Points.FirstOrDefault();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoadingPoints = false;
            OnPropertyChanged(nameof(HasPoints));
            OnPropertyChanged(nameof(NoPoints));
        }
    }

    private async Task LoadFilesAsync()
    {
        _allFiles = new List<RestoreFileItemViewModel>();
        Files.Clear();
        UpdateSelectionSummary();
        ErrorMessage = null;
        ResultMessage = null;

        var job = SelectedJob;
        var point = SelectedPoint;
        if (job is null || point is null)
        {
            return;
        }

        IsLoadingFiles = true;
        try
        {
            var entries = await _client.GetRestoreFilesAsync(job.Id, point.Point.Id);
            if (!ReferenceEquals(SelectedPoint, point))
            {
                return;
            }
            _allFiles = entries.Select(e =>
            {
                var item = new RestoreFileItemViewModel(e);
                item.PropertyChanged += OnFilePropertyChanged;
                return item;
            }).ToList();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoadingFiles = false;
        }
    }

    private void OnFilePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RestoreFileItemViewModel.IsSelected))
        {
            UpdateSelectionSummary();
        }
    }

    private void ApplyFilter()
    {
        var filter = FilterText.Trim();
        Files.Clear();
        foreach (var file in _allFiles)
        {
            if (filter.Length == 0 || file.Path.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                Files.Add(file);
            }
        }
        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        SelectionSummary = string.Format(Loc.Instance["Restore_SelectedCount"], _allFiles.Count(f => f.IsSelected), _allFiles.Count);
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var file in Files)
        {
            file.IsSelected = true;
        }
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var file in Files)
        {
            file.IsSelected = false;
        }
    }

    [RelayCommand]
    private void BrowseTarget()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = Loc.Instance["Restore_Target"],
            UseDescriptionForTitle = true,
        };
        if (Directory.Exists(TargetDirectory))
        {
            dialog.SelectedPath = TargetDirectory;
        }
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            TargetDirectory = dialog.SelectedPath;
        }
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        ErrorMessage = null;
        ResultMessage = null;
        ResultIsError = false;

        if (SelectedJob is null || SelectedPoint is null)
        {
            ErrorMessage = Loc.Instance["Restore_NoPoint"];
            return;
        }
        if (!RestoreToOriginal && string.IsNullOrWhiteSpace(TargetDirectory))
        {
            ErrorMessage = Loc.Instance["Restore_NoTarget"];
            return;
        }
        var files = _allFiles.Where(f => f.IsSelected).Select(f => f.Path).ToList();
        if (files.Count == 0)
        {
            ErrorMessage = Loc.Instance["Restore_NoFiles"];
            return;
        }

        var jobId = SelectedJob.Id;
        var request = new RestoreRequestDto
        {
            JobId = jobId,
            BackupPointId = SelectedPoint.Point.Id,
            Files = files,
            TargetDirectory = TargetDirectory.Trim(),
            RestoreToOriginalLocation = RestoreToOriginal,
            ConflictPolicy = ConflictPolicy,
        };

        IsRestoring = true;
        _stopPolling = false;
        ProgressPercent = 0;
        StageText = Loc.Instance["Restore_Stage_Preparing"];
        CurrentFile = null;

        try
        {
            await _client.StartRestoreAsync(request);
            while (!_stopPolling)
            {
                await Task.Delay(400);
                var progress = await _client.GetRestoreProgressAsync(jobId);
                ProgressPercent = progress.ProgressPercent;
                StageText = progress.Stage is null ? null : Loc.Instance["Restore_Stage_" + progress.Stage];
                CurrentFile = progress.CurrentFile;
                if (!progress.Completed)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(progress.Error))
                {
                    ResultIsError = true;
                    ResultMessage = $"{Loc.Instance["Restore_Failed"]}: {progress.Error}";
                }
                else
                {
                    ResultIsError = false;
                    ResultMessage = progress.Warnings.Count > 0
                        ? string.Format(Loc.Instance["Restore_ResultWithWarnings"], progress.RestoredFiles, progress.SkippedFiles, progress.Warnings.Count)
                        : string.Format(Loc.Instance["Restore_Result"], progress.RestoredFiles, progress.SkippedFiles);
                    if (progress.Warnings.Count > 0)
                    {
                        ResultMessage += "\n" + string.Join("\n", progress.Warnings.Take(10));
                    }
                }
                break;
            }
        }
        catch (Exception ex)
        {
            ResultIsError = true;
            ResultMessage = $"{Loc.Instance["Restore_Failed"]}: {ex.Message}";
        }
        finally
        {
            IsRestoring = false;
            StageText = Loc.Instance["Restore_Stage_Done"];
            CurrentFile = null;
        }
    }

    /// <summary>Called when the dialog is closing: stops polling (the service finishes the restore).</summary>
    public void StopPolling() => _stopPolling = true;
}
