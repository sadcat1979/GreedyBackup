using GreedyBackup.Core.Data;

namespace GreedyBackup.Core.Snapshots;

/// <summary>
/// Removes snapshot sets left behind by a previous service run (crash, power loss).
/// Called once when the service starts.
/// </summary>
public sealed class SnapshotOrphanCleaner
{
    private readonly SnapshotRepository _repository;
    private readonly Func<Guid, bool> _deleteVssSet;
    private readonly Func<string, bool> _deleteWmiSnapshot;
    private readonly Action<string>? _log;

    public SnapshotOrphanCleaner(
        SnapshotRepository repository,
        Func<Guid, bool>? deleteVssSet = null,
        Func<string, bool>? deleteWmiSnapshot = null,
        Action<string>? log = null)
    {
        _repository = repository;
        _deleteVssSet = deleteVssSet ?? AlphaVssProvider.TryDeleteOrphanSet;
        _deleteWmiSnapshot = deleteWmiSnapshot ?? WmiShadowCopyProvider.TryDeleteByDeviceObject;
        _log = log;
    }

    /// <summary>Returns the number of records that were successfully cleaned.</summary>
    public int Cleanup()
    {
        var cleaned = 0;
        foreach (var record in _repository.GetAll())
        {
            var ok = record.Provider.Equals("WMI", StringComparison.OrdinalIgnoreCase)
                ? record.Volumes.Values.All(device => _deleteWmiSnapshot(device))
                : _deleteVssSet(record.SetId);

            if (ok)
            {
                _repository.Remove(record.SetId);
                cleaned++;
                _log?.Invoke($"Removed orphaned snapshot set {record.SetId} ({record.Provider}).");
            }
            else
            {
                _log?.Invoke($"Could not remove orphaned snapshot set {record.SetId} ({record.Provider}); will retry next start.");
            }
        }
        return cleaned;
    }
}
