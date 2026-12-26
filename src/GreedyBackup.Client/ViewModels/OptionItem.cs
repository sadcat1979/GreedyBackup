using System.Globalization;
using GreedyBackup.Client.Localization;

namespace GreedyBackup.Client.ViewModels;

/// <summary>Item of a ComboBox: a typed value plus a localized label.</summary>
public sealed class OptionItem<T>
{
    public T Value { get; }
    public string Label { get; }

    public OptionItem(T value, string label)
    {
        Value = value;
        Label = label;
    }

    public override string ToString() => Label;
}

/// <summary>One day of week with a check state (for weekly schedules).</summary>
public sealed partial class DayOption : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public DayOfWeek Day { get; }

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private bool _isChecked;

    public DayOption(DayOfWeek day, bool isChecked)
    {
        Day = day;
        _isChecked = isChecked;
    }

    public string Label => Loc.Instance[Day switch
    {
        DayOfWeek.Monday => "Day_Mon",
        DayOfWeek.Tuesday => "Day_Tue",
        DayOfWeek.Wednesday => "Day_Wed",
        DayOfWeek.Thursday => "Day_Thu",
        DayOfWeek.Friday => "Day_Fri",
        DayOfWeek.Saturday => "Day_Sat",
        _ => "Day_Sun",
    }];

    public void RefreshLocalization() => OnPropertyChanged(nameof(Label));
}
