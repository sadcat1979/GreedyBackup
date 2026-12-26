using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Chains;

namespace GreedyBackup.Core.Planning;

/// <summary>Chooses the type of the next backup run for a job.</summary>
public static class NextBackupPlanner
{
    public static BackupType Decide(JobDto job, IReadOnlyList<BackupPointDto> points)
    {
        if (job.Type == BackupType.Full)
        {
            return BackupType.Full;
        }

        var completed = points.Where(p => p.Status == "Completed").ToList();
        var built = ChainBuilder.Build(completed);
        if (built.Chains.Count == 0)
        {
            // No usable chain: an incremental would have no base.
            return BackupType.Full;
        }

        var latest = built.Chains.OrderByDescending(c => c.LastStartedUtc).First();
        if (job.FullEveryIncrementals > 0 && latest.Incrementals.Count >= job.FullEveryIncrementals)
        {
            return BackupType.Full;
        }

        return BackupType.Incremental;
    }
}
