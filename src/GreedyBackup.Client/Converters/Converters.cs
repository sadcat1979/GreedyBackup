using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Client.Converters;

/// <summary>Colors a job state (text) according to its severity.</summary>
public sealed class StateToBrushConverter : IValueConverter
{
    private static readonly Brush Muted = Freeze(0x64, 0x74, 0x8B);
    private static readonly Brush Primary = Freeze(0x25, 0x63, 0xEB);
    private static readonly Brush Success = Freeze(0x16, 0xA3, 0x4A);
    private static readonly Brush Warning = Freeze(0xD9, 0x77, 0x06);
    private static readonly Brush Danger = Freeze(0xDC, 0x26, 0x26);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var state = value is JobRunState s ? s : JobRunState.Idle;
        return state switch
        {
            JobRunState.Running or JobRunState.Queued => Primary,
            JobRunState.Completed => Success,
            JobRunState.Warning => Warning,
            JobRunState.Failed => Danger,
            _ => Muted,
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;

    private static Brush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Visible when a string is null or empty (used for error/result banners).</summary>
public sealed class EmptyStringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
