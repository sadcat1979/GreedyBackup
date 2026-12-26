using GreedyBackup.Core.Data;
using GreedyBackup.Core.Snapshots;

namespace GreedyBackup.Tests;

public sealed class SnapshotOrphanCleanerTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Database _db;
    private readonly SnapshotRepository _repo;

    public SnapshotOrphanCleanerTests()
    {
        _db = new Database(Path.Combine(_dir.Root, "test.db"));
        _db.Initialize();
        _repo = new SnapshotRepository(_db);
    }

    private SnapshotRecord VssRecord(string id) => new()
    {
        SetId = Guid.Parse(id),
        JobId = "job",
        Provider = "AlphaVSS",
        CreatedUtc = DateTimeOffset.UtcNow,
        Volumes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\"] = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy1",
        },
    };

    private SnapshotRecord WmiRecord(string id) => new()
    {
        SetId = Guid.Parse(id),
        JobId = "job",
        Provider = "WMI",
        CreatedUtc = DateTimeOffset.UtcNow,
        Volumes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\"] = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy2",
        },
    };

    [Fact]
    public void Cleanup_removes_vss_and_wmi_orphans()
    {
        _repo.Add(VssRecord("11111111-1111-1111-1111-111111111111"));
        _repo.Add(WmiRecord("22222222-2222-2222-2222-222222222222"));

        var deletedSets = new List<Guid>();
        var deletedDevices = new List<string>();
        var cleaner = new SnapshotOrphanCleaner(
            _repo,
            deleteVssSet: id => { deletedSets.Add(id); return true; },
            deleteWmiSnapshot: device => { deletedDevices.Add(device); return true; });

        var cleaned = cleaner.Cleanup();

        Assert.Equal(2, cleaned);
        Assert.Empty(_repo.GetAll());
        Assert.Single(deletedSets);
        Assert.Single(deletedDevices);
    }

    [Fact]
    public void Cleanup_keeps_record_when_deletion_fails()
    {
        var record = VssRecord("33333333-3333-3333-3333-333333333333");
        _repo.Add(record);

        var cleaner = new SnapshotOrphanCleaner(
            _repo,
            deleteVssSet: _ => false,
            deleteWmiSnapshot: _ => true);

        var cleaned = cleaner.Cleanup();

        Assert.Equal(0, cleaned);
        Assert.Single(_repo.GetAll());
    }

    [Fact]
    public void Repository_roundtrips_volumes()
    {
        var record = VssRecord("44444444-4444-4444-4444-444444444444");
        _repo.Add(record);

        var loaded = Assert.Single(_repo.GetAll());
        Assert.Equal(record.SetId, loaded.SetId);
        Assert.Equal("AlphaVSS", loaded.Provider);
        Assert.Equal(@"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy1", loaded.Volumes[@"C:\"]);

        _repo.Remove(record.SetId);
        Assert.Empty(_repo.GetAll());
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            _dir.Dispose();
        }
        catch
        {
            // best effort
        }
    }
}
