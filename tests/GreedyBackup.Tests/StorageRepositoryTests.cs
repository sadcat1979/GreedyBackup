using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Data;

namespace GreedyBackup.Tests;

public sealed class StorageRepositoryTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly Database _db;

    public StorageRepositoryTests()
    {
        _db = new Database(Path.Combine(_temp.Root, "test.db"));
        _db.Initialize();
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Upsert_Get_Delete_Roundtrip()
    {
        var repo = new StorageRepository(_db);
        var storage = new StorageTargetDto
        {
            Name = "Local",
            Kind = StorageKind.LocalFolder,
            Location = _temp.Combine("backups"),
        };

        repo.Upsert(storage);
        Assert.Equal("Local", repo.Get(storage.Id)!.Name);
        Assert.Equal(storage.Location, repo.Get(storage.Id)!.Location);
        Assert.Single(repo.GetAll());

        storage.Name = "Renamed";
        repo.Upsert(storage);
        Assert.Single(repo.GetAll());
        Assert.Equal("Renamed", repo.Get(storage.Id)!.Name);

        Assert.True(repo.Delete(storage.Id));
        Assert.Null(repo.Get(storage.Id));
    }

    [Fact]
    public void ImportFromJobs_copies_embedded_targets_only_once()
    {
        var target = new StorageTargetDto
        {
            Name = "Legacy",
            Kind = StorageKind.LocalFolder,
            Location = _temp.Combine("legacy"),
        };
        var jobs = new JobRepository(_db);
        jobs.Upsert(new JobDto { Name = "Old job", Targets = { target } });

        var repo = new StorageRepository(_db);
        Assert.Equal(1, repo.ImportFromJobs());
        Assert.Equal(0, repo.ImportFromJobs());
        Assert.Equal(target.Id, repo.GetAll().Single().Id);
        Assert.Equal(target.Location, repo.GetAll().Single().Location);
    }
}
