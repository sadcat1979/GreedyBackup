using CommunityToolkit.Mvvm.ComponentModel;
using GreedyBackup.Client.Localization;
using GreedyBackup.Client.Services;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Client.ViewModels;

/// <summary>Row of the jobs list: the job configuration plus its live status.</summary>
public sealed partial class JobItemViewModel : ObservableObject
{
    public JobDto Job { get; }

    [ObservableProperty] private JobRunState _state = JobRunState.Idle;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string? _currentStage;
    [ObservableProperty] private string? _lastError;
    [ObservableProperty] private DateTimeOffset? _lastRunUtc;
    [ObservableProperty] private DateTimeOffset? _nextRunUtc;

    public JobItemViewModel(JobDto job) => Job = job;

    public string Id => Job.Id;
    public string Name => Job.Name;
    public string TypeText => Loc.Instance[Job.Type == BackupType.Full ? "Type_Full" : "Type_Incremental"];
    public string ScheduleText => Format.Schedule(Job.Schedule);
    public string SourcesText => string.Join("; ", Job.Sources);
    public string TargetsText => string.Join("; ", Job.Targets.Select(t => $"{t.Name} ({Loc.Instance[$"Kind_{t.Kind}"]})"));
    public string StateText => Loc.Instance[$"State_{State}"];
    public string ProgressText => string.Format(Loc.Instance["Jobs_ProgressPercent"], ProgressPercent);
    public bool IsRunning => State is JobRunState.Running or JobRunState.Queued;
    public bool CanCancel => IsRunning;
    public bool HasError => !string.IsNullOrEmpty(LastError);
    public string LastRunText => Format.DateTime(LastRunUtc);
    public string NextRunText => Format.DateTime(NextRunUtc);
    public string StageText => CurrentStage ?? "—";
    public string DetailsText => $"{TypeText} · {ScheduleText}";

    public void ApplyStatus(JobStatusDto status)
    {
        State = status.State;
        ProgressPercent = status.ProgressPercent;
        CurrentStage = status.CurrentStage;
        LastError = status.LastError;
        LastRunUtc = status.LastRunUtc;
        NextRunUtc = status.NextRunUtc;
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(TypeText));
        OnPropertyChanged(nameof(ScheduleText));
        OnPropertyChanged(nameof(SourcesText));
        OnPropertyChanged(nameof(TargetsText));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(DetailsText));
    }

    partial void OnStateChanged(JobRunState value)
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanCancel));
    }

    partial void OnProgressPercentChanged(double value) => OnPropertyChanged(nameof(ProgressText));
    partial void OnLastErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnLastRunUtcChanged(DateTimeOffset? value) => OnPropertyChanged(nameof(LastRunText));
    partial void OnNextRunUtcChanged(DateTimeOffset? value) => OnPropertyChanged(nameof(NextRunText));
    partial void OnCurrentStageChanged(string? value) => OnPropertyChanged(nameof(StageText));
}
