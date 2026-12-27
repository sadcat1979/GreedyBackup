using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Data;

namespace GreedyBackup.Tests;

public sealed class BackupPointRepositoryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly Database _db;

    public BackupPointRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GreedyBackupTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new Database(Path.Combine(_tempDir, "test.db"));
        _db.Initialize();
    }

    [Fact]
    public void Upsert_PersistsSplitArchiveParts()
    {
        var jobs = new JobRepository(_db);
        var job = new JobDto { Name = "SplitJob" };
        jobs.Upsert(job);

        var points = new BackupPointRepository(_db);
        var point = new BackupPointDto
        {
            Id = "p1",
            JobId = job.Id,
            Type = BackupType.Full,
            StartedUtc = DateTimeOffset.UtcNow,
            Status = "Completed",
            ArchiveKey = "a.7z.001",
            ArchiveParts = { "a.7z.001", "a.7z.002", "a.7z.003" },
        };
        points.Upsert(point);

        var loaded = points.Get("p1");
        Assert.NotNull(loaded);
        Assert.Equal(3, loaded!.ArchiveParts.Count);
        Assert.Equal("a.7z.001", loaded.ArchiveKey);
    }

    [Fact]
    public void Manifest_ReplaceAndGet_Roundtrip()
    {
        var jobs = new JobRepository(_db);
        var job = new JobDto { Name = "ManifestJob" };
        jobs.Upsert(job);

        var points = new BackupPointRepository(_db);
        points.Upsert(new BackupPointDto
        {
            Id = "p2",
            JobId = job.Id,
            Type = BackupType.Incremental,
            ParentId = "p1",
            StartedUtc = DateTimeOffset.UtcNow,
            Status = "Completed",
        });

        points.ReplaceManifest("p2", new[]
        {
            new ManifestEntryDto { Path = @"C:\data\a.txt", EntryType = "File", Size = 10, ChangeKind = "Added" },
            new ManifestEntryDto { Path = @"C:\data\b.txt", EntryType = "File", Size = 20, ChangeKind = "Modified" },
        });

        var manifest = points.GetManifest("p2");
        Assert.Equal(2, manifest.Count);
        Assert.Equal("Added", manifest[0].ChangeKind);
    }

    [Fact]
    public void Archive_layout_is_persisted()
    {
        var jobs = new JobRepository(_db);
        var job = new JobDto { Name = "LayoutJob" };
        jobs.Upsert(job);

        var points = new BackupPointRepository(_db);
        points.Upsert(new BackupPointDto
        {
            Id = "layout",
            JobId = job.Id,
            Type = BackupType.Full,
            StartedUtc = DateTimeOffset.UtcNow,
            Status = "Completed",
            ArchiveLayout = ArchivePathLayout.Absolute,
        });

        Assert.Equal(ArchivePathLayout.Absolute, points.Get("layout")!.ArchiveLayout);
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // best effort cleanup
        }
    }
}
