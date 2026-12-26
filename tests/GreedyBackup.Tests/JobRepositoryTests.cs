using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Data;

namespace GreedyBackup.Tests;

public sealed class JobRepositoryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly Database _db;

    public JobRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GreedyBackupTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new Database(Path.Combine(_tempDir, "test.db"));
        _db.Initialize();
    }

    [Fact]
    public void Upsert_Get_Delete_Roundtrip()
    {
        var repo = new JobRepository(_db);
        var job = new JobDto
        {
            Name = "Documents",
            Sources = { @"C:\Users\Test\Documents" },
            Targets = { new StorageTargetDto { Kind = StorageKind.LocalFolder, Location = @"D:\Backups" } },
        };

        repo.Upsert(job);

        var loaded = repo.Get(job.Id);
        Assert.NotNull(loaded);
        Assert.Equal("Documents", loaded!.Name);
        Assert.Single(loaded.Targets);
        Assert.Equal(StorageKind.LocalFolder, loaded.Targets[0].Kind);

        var all = repo.GetAll();
        Assert.Contains(all, j => j.Id == job.Id);

        Assert.True(repo.Delete(job.Id));
        Assert.Null(repo.Get(job.Id));
    }

    [Fact]
    public void Upsert_UpdatesExistingJob()
    {
        var repo = new JobRepository(_db);
        var job = new JobDto { Name = "A" };
        repo.Upsert(job);

        job.Name = "B";
        repo.Upsert(job);

        Assert.Single(repo.GetAll());
        Assert.Equal("B", repo.Get(job.Id)!.Name);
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
