using System.Globalization;
using GreedyBackup.Client.Localization;
using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Client.Services;

/// <summary>Display formatting shared by the views.</summary>
public static class Format
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Size(long? bytes)
    {
        if (bytes is null)
        {
            return "—";
        }
        double value = bytes.Value;
        string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        var i = 0;
        while (value >= 1024 && i < units.Length - 1)
        {
            value /= 1024;
            i++;
        }
        return i == 0 ? $"{value:0} {units[i]}" : $"{value:0.#} {units[i]}";
    }

    public static string DateTime(DateTimeOffset? value)
        => value is null ? "—" : value.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Inv);

    public static string Schedule(ScheduleDto schedule)
    {
        var loc = Loc.Instance;
        var time = schedule.Time.ToString("HH:mm", Inv);
        return schedule.Kind switch
        {
            ScheduleKind.Daily => $"{loc["Schedule_Daily"]}, {time}",
            ScheduleKind.Weekly => $"{loc["Schedule_Weekly"]}: {string.Join(", ", schedule.Days.OrderBy(DayIndex).Select(DayShort))} {time}",
            ScheduleKind.AtStartup => loc["Schedule_AtStartup"],
            ScheduleKind.OnDriveConnected => $"{loc["Schedule_OnDriveConnected"]}: {schedule.DriveRoot}",
            _ => time,
        };
    }

    public static string DayShort(DayOfWeek day) => Loc.Instance[day switch
    {
        DayOfWeek.Monday => "Day_Mon",
        DayOfWeek.Tuesday => "Day_Tue",
        DayOfWeek.Wednesday => "Day_Wed",
        DayOfWeek.Thursday => "Day_Thu",
        DayOfWeek.Friday => "Day_Fri",
        DayOfWeek.Saturday => "Day_Sat",
        _ => "Day_Sun",
    }];

    /// <summary>Orders days from Monday to Sunday (DayOfWeek.Sunday = 0 goes last).</summary>
    public static int DayIndex(DayOfWeek day) => day == DayOfWeek.Sunday ? 7 : (int)day;
}
