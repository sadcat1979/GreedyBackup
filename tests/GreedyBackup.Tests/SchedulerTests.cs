using GreedyBackup.Contracts.Dto;
using GreedyBackup.Service;

namespace GreedyBackup.Tests;

public sealed class SchedulerTests
{
    [Fact]
    public void Daily_before_time_returns_today()
    {
        var schedule = new ScheduleDto { Kind = ScheduleKind.Daily, Time = new TimeOnly(2, 0) };
        var reference = new DateTimeOffset(new DateTime(2026, 3, 10, 1, 0, 0, DateTimeKind.Local));

        var next = SchedulerWorker.NextAfter(schedule, reference);

        Assert.Equal(reference.Date.AddHours(2), next!.Value.LocalDateTime);
    }

    [Fact]
    public void Daily_after_time_returns_tomorrow()
    {
        var schedule = new ScheduleDto { Kind = ScheduleKind.Daily, Time = new TimeOnly(2, 0) };
        var reference = new DateTimeOffset(new DateTime(2026, 3, 10, 10, 0, 0, DateTimeKind.Local));

        var next = SchedulerWorker.NextAfter(schedule, reference);

        Assert.Equal(reference.Date.AddDays(1).AddHours(2), next!.Value.LocalDateTime);
    }

    [Fact]
    public void Daily_at_exact_time_moves_to_next_day()
    {
        var schedule = new ScheduleDto { Kind = ScheduleKind.Daily, Time = new TimeOnly(2, 0) };
        var reference = new DateTimeOffset(new DateTime(2026, 3, 10, 2, 0, 0, DateTimeKind.Local));

        var next = SchedulerWorker.NextAfter(schedule, reference);

        Assert.Equal(reference.Date.AddDays(1).AddHours(2), next!.Value.LocalDateTime);
    }

    [Fact]
    public void Weekly_picks_the_next_selected_day()
    {
        var reference = new DateTimeOffset(new DateTime(2026, 3, 10, 10, 0, 0, DateTimeKind.Local)); // Tuesday
        var schedule = new ScheduleDto
        {
            Kind = ScheduleKind.Weekly,
            Time = new TimeOnly(3, 30),
            Days = { DayOfWeek.Friday, DayOfWeek.Tuesday },
        };

        var next = SchedulerWorker.NextAfter(schedule, reference);

        Assert.Equal(DayOfWeek.Friday, next!.Value.LocalDateTime.DayOfWeek);
        Assert.Equal(new TimeOnly(3, 30), TimeOnly.FromDateTime(next.Value.LocalDateTime));
    }

    [Fact]
    public void Weekly_without_days_defaults_to_monday()
    {
        var reference = new DateTimeOffset(new DateTime(2026, 3, 10, 10, 0, 0, DateTimeKind.Local)); // Tuesday
        var schedule = new ScheduleDto { Kind = ScheduleKind.Weekly, Time = new TimeOnly(4, 0) };

        var next = SchedulerWorker.NextAfter(schedule, reference);

        Assert.Equal(DayOfWeek.Monday, next!.Value.LocalDateTime.DayOfWeek);
    }

    [Fact]
    public void Non_clock_schedules_have_no_next_time()
    {
        var reference = DateTimeOffset.UtcNow;
        Assert.Null(SchedulerWorker.NextAfter(new ScheduleDto { Kind = ScheduleKind.AtStartup }, reference));
        Assert.Null(SchedulerWorker.NextAfter(new ScheduleDto { Kind = ScheduleKind.OnDriveConnected }, reference));
    }
}
