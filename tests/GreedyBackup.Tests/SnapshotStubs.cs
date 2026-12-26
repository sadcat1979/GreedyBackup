using GreedyBackup.Core.Snapshots;

namespace GreedyBackup.Tests;

internal sealed class StubSnapshotSet : ISnapshotSet
{
    public Guid SetId { get; init; } = Guid.NewGuid();
    public IReadOnlyDictionary<string, string> VolumeSnapshots { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public bool Disposed { get; private set; }
    public int DisposeCount { get; private set; }

    public string MapPath(string originalPath)
    {
        if (!SnapshotPathMapper.TryGetVolumeRoot(originalPath, out var root))
        {
            throw new SnapshotException($"Path '{originalPath}' is not on a local volume.");
        }
        if (!VolumeSnapshots.TryGetValue(root, out var device))
        {
            throw new SnapshotException($"Volume {root} is not part of the snapshot set.");
        }
        return SnapshotPathMapper.Map(root, device, originalPath);
    }

    public string MapPathForArchiver(string originalPath) => MapPath(originalPath);

    public void Dispose()
    {
        Disposed = true;
        DisposeCount++;
    }
}

internal sealed class StubSnapshotProvider : ISnapshotProvider
{
    public string Name { get; init; } = "Stub";
    public Func<IEnumerable<string>, ISnapshotSet>? Factory { get; set; }
    public Exception? FailWith { get; set; }
    public int CallCount { get; private set; }
    public List<string> LastVolumes { get; } = new();

    public ISnapshotSet CreateSnapshotSet(IEnumerable<string> volumes)
    {
        CallCount++;
        LastVolumes.Clear();
        LastVolumes.AddRange(volumes);
        if (FailWith is not null)
        {
            throw FailWith;
        }
        if (Factory is null)
        {
            throw new InvalidOperationException("StubSnapshotProvider.Factory is not set.");
        }
        return Factory(volumes);
    }
}
