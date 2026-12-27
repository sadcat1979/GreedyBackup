using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Chains;
using GreedyBackup.Core.Planning;
using GreedyBackup.Core.Retention;

namespace GreedyBackup.Tests;

public sealed class ChainAndRetentionTests
{
    private static readonly DateTimeOffset Base = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static BackupPointDto Point(
        string id,
        BackupType type,
        string? parent,
        int day,
        string status = "Completed") => new()
        {
            Id = id,
            JobId = "job",
            Type = type,
            ParentId = parent,
            StartedUtc = Base.AddDays(day),
            Status = status,
        };

    private static List<BackupPointDto> SamplePoints() => new()
    {
        Point("f1", BackupType.Full, null, 1),
        Point("i1", BackupType.Incremental, "f1", 2),
        Point("i2", BackupType.Incremental, "i1", 3),
        Point("f2", BackupType.Full, null, 10),
        Point("i3", BackupType.Incremental, "f2", 11),
        Point("orphan", BackupType.Incremental, "missing", 4),
    };

    [Fact]
    public void Chains_are_grouped_by_parent_links()
    {
        var result = ChainBuilder.Build(SamplePoints());

        Assert.Equal(2, result.Chains.Count);
        Assert.Equal("f1", result.Chains[0].Root.Id);
        Assert.Equal(new[] { "i1", "i2" }, result.Chains[0].Incrementals.Select(p => p.Id));
        Assert.Equal("f2", result.Chains[1].Root.Id);
        Assert.Single(result.Chains[1].Incrementals);
        Assert.Single(result.Orphans);
        Assert.Equal("orphan", result.Orphans[0].Id);
    }

    [Fact]
    public void Retention_by_chain_count_removes_oldest_chain_entirely()
    {
        var decision = RetentionEngine.Evaluate(
            SamplePoints(),
            new RetentionPolicy { KeepChains = 1 },
            Base.AddDays(20));

        var ids = decision.PointsToDelete.Select(p => p.Id).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "f1", "i1", "i2", "orphan" }, ids);
    }

    [Fact]
    public void Retention_by_days_keeps_recent_chain_and_its_dependencies()
    {
        var decision = RetentionEngine.Evaluate(
            SamplePoints(),
            new RetentionPolicy { KeepDays = 10 },
            Base.AddDays(20));

        var ids = decision.PointsToDelete.Select(p => p.Id).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "f1", "i1", "i2", "orphan" }, ids);
        Assert.DoesNotContain(decision.PointsToDelete, p => p.Id is "f2" or "i3");
    }

    [Fact]
    public void Retention_all_mode_deletes_a_chain_violating_either_limit()
    {
        var decision = RetentionEngine.Evaluate(
            SamplePoints(),
            new RetentionPolicy { KeepChains = 2, KeepDays = 5, CombineMode = RetentionCombineMode.All },
            Base.AddDays(14));

        var ids = decision.PointsToDelete.Select(p => p.Id).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "f1", "i1", "i2", "orphan" }, ids);
        Assert.DoesNotContain(decision.PointsToDelete, p => p.Id is "f2" or "i3");
    }

    [Fact]
    public void Retention_all_mode_counts_chains_after_expired_chains_are_removed()
    {
        var points = new List<BackupPointDto>
        {
            Point("old", BackupType.Full, null, 1),
            Point("mid", BackupType.Full, null, 10),
            Point("new", BackupType.Full, null, 11),
        };

        var decision = RetentionEngine.Evaluate(
            points,
            new RetentionPolicy { KeepChains = 2, KeepDays = 5, CombineMode = RetentionCombineMode.All },
            Base.AddDays(14));

        var ids = decision.PointsToDelete.Select(p => p.Id).ToList();
        Assert.Equal(new[] { "old" }, ids);
    }

    [Fact]
    public void Retention_any_mode_keeps_a_chain_that_satisfies_one_limit()
    {
        // f1 is older than 5 days but still within the 2-chain limit, so "either limit" keeps it.
        var decision = RetentionEngine.Evaluate(
            SamplePoints(),
            new RetentionPolicy { KeepChains = 2, KeepDays = 5, CombineMode = RetentionCombineMode.Any },
            Base.AddDays(14));

        var ids = decision.PointsToDelete.Select(p => p.Id).ToList();
        Assert.Equal(new[] { "orphan" }, ids);
    }

    [Fact]
    public void Retention_any_mode_deletes_a_chain_violating_both_limits()
    {
        var decision = RetentionEngine.Evaluate(
            SamplePoints(),
            new RetentionPolicy { KeepChains = 1, KeepDays = 5, CombineMode = RetentionCombineMode.Any },
            Base.AddDays(14));

        var ids = decision.PointsToDelete.Select(p => p.Id).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "f1", "i1", "i2", "orphan" }, ids);
        Assert.DoesNotContain(decision.PointsToDelete, p => p.Id is "f2" or "i3");
    }

    [Fact]
    public void Retention_any_mode_still_applies_a_single_active_limit()
    {
        var decision = RetentionEngine.Evaluate(
            SamplePoints(),
            new RetentionPolicy { KeepChains = 1, KeepDays = 0, CombineMode = RetentionCombineMode.Any },
            Base.AddDays(20));

        var ids = decision.PointsToDelete.Select(p => p.Id).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "f1", "i1", "i2", "orphan" }, ids);
    }

    [Fact]
    public void Failed_and_cancelled_points_are_always_removed()
    {
        var points = SamplePoints();
        points.Add(Point("bad", BackupType.Incremental, "f1", 5, "Failed"));
        points.Add(Point("cancel", BackupType.Full, null, 6, "Cancelled"));

        var decision = RetentionEngine.Evaluate(points, new RetentionPolicy(), Base.AddDays(20));

        var ids = decision.PointsToDelete.Select(p => p.Id).ToList();
        Assert.Contains("bad", ids);
        Assert.Contains("cancel", ids);
        Assert.Contains("orphan", ids);
    }

    [Fact]
    public void Planner_chooses_full_when_no_chain_exists()
    {
        var job = new JobDto { Type = BackupType.Incremental };
        Assert.Equal(BackupType.Full, NextBackupPlanner.Decide(job, Array.Empty<BackupPointDto>()));
    }

    [Fact]
    public void Planner_chooses_incremental_while_chain_has_room()
    {
        var job = new JobDto { Type = BackupType.Incremental, FullEveryIncrementals = 3 };
        var points = new List<BackupPointDto>
        {
            Point("f1", BackupType.Full, null, 1),
            Point("i1", BackupType.Incremental, "f1", 2),
        };

        Assert.Equal(BackupType.Incremental, NextBackupPlanner.Decide(job, points));
    }

    [Fact]
    public void Planner_starts_new_full_after_n_incrementals()
    {
        var job = new JobDto { Type = BackupType.Incremental, FullEveryIncrementals = 2 };
        var points = new List<BackupPointDto>
        {
            Point("f1", BackupType.Full, null, 1),
            Point("i1", BackupType.Incremental, "f1", 2),
            Point("i2", BackupType.Incremental, "i1", 3),
        };

        Assert.Equal(BackupType.Full, NextBackupPlanner.Decide(job, points));
    }

    [Fact]
    public void Planner_honours_explicit_full_job()
    {
        var job = new JobDto { Type = BackupType.Full };
        var points = new List<BackupPointDto> { Point("f1", BackupType.Full, null, 1) };
        Assert.Equal(BackupType.Full, NextBackupPlanner.Decide(job, points));
    }
}
