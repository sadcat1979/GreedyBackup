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

        var ageExceeded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chain in built.Chains)
        {
            if (policy.KeepDays > 0 && chain.LastStartedUtc < now.AddDays(-policy.KeepDays))
            {
                ageExceeded.Add(chain.Root.Id);
            }
        }

        var newestFirst = built.Chains.OrderByDescending(c => c.LastStartedUtc).ToList();
        if (policy.KeepChains > 0 && policy.KeepDays > 0 && policy.CombineMode == RetentionCombineMode.Any)
        {
            // OR: a chain is deleted only when it violates both limits. "Too many" is evaluated
            // among all completed chains so an old chain can survive on the count rule.
            for (var i = 0; i < newestFirst.Count; i++)
            {
                if (i >= policy.KeepChains && ageExceeded.Contains(newestFirst[i].Root.Id))
                {
                    toDelete.AddRange(newestFirst[i].All);
                }
            }
            return new RetentionDecision { PointsToDelete = toDelete };
        }

        // AND (both limits active) and every single-limit policy: first remove chains that are
        // too old, then keep at most N of the surviving newest chains.
        if (policy.KeepDays > 0)
        {
            foreach (var chain in built.Chains.Where(c => ageExceeded.Contains(c.Root.Id)))
            {
                toDelete.AddRange(chain.All);
            }
        }
        if (policy.KeepChains > 0)
        {
            var survivors = newestFirst.Where(c => !ageExceeded.Contains(c.Root.Id)).ToList();
            foreach (var chain in survivors.Skip(policy.KeepChains))
            {
                toDelete.AddRange(chain.All);
            }
        }

        return new RetentionDecision { PointsToDelete = toDelete };
    }
}
