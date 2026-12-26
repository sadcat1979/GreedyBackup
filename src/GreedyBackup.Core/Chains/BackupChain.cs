using GreedyBackup.Contracts.Dto;

namespace GreedyBackup.Core.Chains;

/// <summary>A full backup followed by its dependent incrementals.</summary>
public sealed class BackupChain
{
    public required BackupPointDto Root { get; init; }
    public required IReadOnlyList<BackupPointDto> Incrementals { get; init; }

    public IEnumerable<BackupPointDto> All
    {
        get
        {
            yield return Root;
            foreach (var i in Incrementals)
            {
                yield return i;
            }
        }
    }

    /// <summary>Timestamp of the newest point in the chain.</summary>
    public DateTimeOffset LastStartedUtc =>
        Incrementals.Count > 0 ? Incrementals[^1].StartedUtc : Root.StartedUtc;
}
