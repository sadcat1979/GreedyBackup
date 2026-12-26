using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Chains;

namespace GreedyBackup.Core.Retention;

public sealed class RetentionDecision
{
    public required IReadOnlyList<BackupPointDto> PointsToDelete { get; init; }
}

/// <summary>
/// Decides which backup points can be deleted. Old chains are removed entirely
/// (full + all its incrementals), so no surviving incremental loses its parent.
/// </summary>
public static class RetentionEngine
{
    public static RetentionDecision Evaluate(
        IReadOnlyList<BackupPointDto> points,
        RetentionPolicy policy,
        DateTimeOffset now)
    {
        var toDelete = new List<BackupPointDto>();
        var completed = new List<BackupPointDto>();

        foreach (var p in points)
        {
            if (p.Status == "Completed")
            {
                completed.Add(p);
            }
            else if (p.Status is "Failed" or "Cancelled")
            {
                toDelete.Add(p);
            }
            // Running/Queued points are never touched.
        }

        var built = ChainBuilder.Build(completed);
        toDelete.AddRange(built.Orphans);

        var survivors = new List<BackupChain>();
        foreach (var chain in built.Chains)
        {
            if (policy.KeepDays > 0 && chain.LastStartedUtc < now.AddDays(-policy.KeepDays))
            {
                toDelete.AddRange(chain.All);
            }
            else
            {
                survivors.Add(chain);
            }
        }

        if (policy.KeepChains > 0 && survivors.Count > policy.KeepChains)
        {
            // Keep the newest chains.
            foreach (var chain in survivors
                         .OrderByDescending(c => c.LastStartedUtc)
                         .Skip(policy.KeepChains))
            {
                toDelete.AddRange(chain.All);
            }
        }

        return new RetentionDecision { PointsToDelete = toDelete };
    }
}
