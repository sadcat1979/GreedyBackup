using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Core.Chains;

public sealed class ChainBuildResult
{
    /// <summary>Chains sorted by root start time (oldest first).</summary>
    public required IReadOnlyList<BackupChain> Chains { get; init; }

    /// <summary>Incrementals whose parent is missing (cannot be restored without a full backup).</summary>
    public required IReadOnlyList<BackupPointDto> Orphans { get; init; }
}

/// <summary>Groups completed backup points into Full -> Incremental -> ... chains.</summary>
public static class ChainBuilder
{
    public static ChainBuildResult Build(IEnumerable<BackupPointDto> points)
    {
        var completed = points
            .Where(p => p.Status == "Completed")
            .OrderBy(p => p.StartedUtc)
            .ToList();

        var rootById = new Dictionary<string, BackupPointDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in completed.Where(p => p.Type == BackupType.Full))
        {
            rootById[p.Id] = p;
        }

        // Maps every point id in a chain to the chain's root id.
        var chainOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in rootById.Keys)
        {
            chainOf[id] = id;
        }

        var incrementalsByRoot = new Dictionary<string, List<BackupPointDto>>(StringComparer.OrdinalIgnoreCase);
        var orphans = new List<BackupPointDto>();

        foreach (var p in completed.Where(p => p.Type == BackupType.Incremental))
        {
            if (p.ParentId is not null && chainOf.TryGetValue(p.ParentId, out var rootId))
            {
                chainOf[p.Id] = rootId;
                if (!incrementalsByRoot.TryGetValue(rootId, out var list))
                {
                    list = new List<BackupPointDto>();
                    incrementalsByRoot[rootId] = list;
                }
                list.Add(p);
            }
            else
            {
                orphans.Add(p);
            }
        }

        var chains = rootById.Values
            .OrderBy(r => r.StartedUtc)
            .Select(r => new BackupChain
            {
                Root = r,
                Incrementals = incrementalsByRoot.TryGetValue(r.Id, out var list)
                    ? list
                    : Array.Empty<BackupPointDto>(),
            })
            .ToList();

        return new ChainBuildResult { Chains = chains, Orphans = orphans };
    }
}
