using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GreedyBackup.Client.Localization;
using GreedyBackup.Client.Services;
using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Client.ViewModels;

public sealed class LogEntryItemViewModel
{
    public string TimeText { get; }
    public string LevelText { get; }
    public string JobName { get; }
    public string Message { get; }
    public string? Exception { get; }
    public bool HasException => !string.IsNullOrEmpty(Exception);
    public string Level { get; }

    public LogEntryItemViewModel(LogEntryDto dto, string? jobName)
    {
        TimeText = Format.DateTime(dto.TimestampUtc);
        Level = dto.Level;
        LevelText = Loc.Instance[dto.Level switch
        {
            "Warning" => "Level_Warning",
            "Error" or "Fatal" => "Level_Error",
            _ => "Level_Information",
        }];
        JobName = jobName ?? string.Empty;
        Message = dto.Message;
        Exception = dto.Exception;
    }
}

public sealed partial class LogsViewModel : ObservableObject
{
    private readonly BackupServiceClient _client;
    private IReadOnlyList<JobDto> _jobs = Array.Empty<JobDto>();
    private bool _suppressReload;

    public ObservableCollection<LogEntryItemViewModel> Entries { get; } = new();
    public ObservableCollection<OptionItem<string>> LevelOptions { get; } = new();
    public ObservableCollection<OptionItem<string>> JobOptions { get; } = new();

    [ObservableProperty] private OptionItem<string>? _selectedLevel;
    [ObservableProperty] private OptionItem<string>? _selectedJob;
    [ObservableProperty] private bool _autoRefresh = true;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isEmpty;

    public LogsViewModel(BackupServiceClient client)
    {
        _client = client;
        _suppressReload = true;
        RebuildOptions();
        _suppressReload = false;
        SelectedLevel = LevelOptions[0];
        SelectedJob = JobOptions[0];
    }

    public void SetJobs(IReadOnlyList<JobDto> jobs)
    {
        _jobs = jobs;
        _suppressReload = true;
        try
        {
            RebuildOptions();
        }
        finally
        {
            _suppressReload = false;
        }
    }

    private void RebuildOptions()
    {
        var level = SelectedLevel?.Value;
        var jobId = SelectedJob?.Value;

        LevelOptions.Clear();
        LevelOptions.Add(new OptionItem<string>("", Loc.Instance["Common_All"]));
        LevelOptions.Add(new OptionItem<string>("Information", Loc.Instance["Level_Information"]));
        LevelOptions.Add(new OptionItem<string>("Warning", Loc.Instance["Level_Warning"]));
        LevelOptions.Add(new OptionItem<string>("Error", Loc.Instance["Level_Error"]));

        JobOptions.Clear();
        JobOptions.Add(new OptionItem<string>("", Loc.Instance["Common_All"]));
        foreach (var job in _jobs.OrderBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            JobOptions.Add(new OptionItem<string>(job.Id, job.Name));
        }

        SelectedLevel = LevelOptions.FirstOrDefault(o => o.Value == level) ?? LevelOptions[0];
        SelectedJob = JobOptions.FirstOrDefault(o => o.Value == jobId) ?? JobOptions[0];
    }

    partial void OnSelectedLevelChanged(OptionItem<string>? value)
    {
        if (!_suppressReload)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnSelectedJobChanged(OptionItem<string>? value)
    {
        if (!_suppressReload)
        {
            _ = RefreshAsync();
        }
    }

    /// <summary>Called after a language switch: rebuilds labels and reloads entries.</summary>
    public async Task ReloadAsync()
    {
        _suppressReload = true;
        try
        {
            RebuildOptions();
        }
        finally
        {
            _suppressReload = false;
        }
        await RefreshAsync();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsLoading)
        {
            return;
        }
        try
        {
            IsLoading = true;
            Error = null;
            var level = string.IsNullOrEmpty(SelectedLevel?.Value) ? null : SelectedLevel!.Value;
            var jobId = string.IsNullOrEmpty(SelectedJob?.Value) ? null : SelectedJob!.Value;
            var entries = await _client.GetLogsAsync(0, 500, level, jobId);

            var names = _jobs.ToDictionary(j => j.Id, j => j.Name, StringComparer.OrdinalIgnoreCase);
            Entries.Clear();
            foreach (var entry in entries)
            {
                string? jobName = null;
                if (!string.IsNullOrEmpty(entry.JobId))
                {
                    jobName = names.TryGetValue(entry.JobId, out var name) ? name : entry.JobId;
                }
                Entries.Add(new LogEntryItemViewModel(entry, jobName));
            }
            IsEmpty = Entries.Count == 0;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task ClearAsync()
    {
        var answer = System.Windows.MessageBox.Show(
            Loc.Instance["Logs_ClearConfirm"],
            Loc.Instance["App_Title"],
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question);
        if (answer != System.Windows.MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            Error = null;
            await _client.ClearLogsAsync();
            Entries.Clear();
            IsEmpty = true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            System.Windows.MessageBox.Show(
                ex.Message,
                Loc.Instance["Common_ErrorTitle"],
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Warning);
        }
    }
}
