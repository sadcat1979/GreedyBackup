using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Archivers;
using GreedyBackup.Core.Data;
using GreedyBackup.Core.Restore;
using GreedyBackup.Core.Security;
using GreedyBackup.Core.Snapshots;
using GreedyBackup.Core.Storage;
using GreedyBackup.Service;

namespace GreedyBackup.Tests;

/// <summary>
/// Opening an existing database must import destination definitions embedded in old jobs and
/// move their job-scoped secrets to the shared storage repository.
/// </summary>
public sealed class LegacyStorageMigrationTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Existing_job_target_and_legacy_password_are_migrated_on_service_start()
    {
        var db = new Database(Path.Combine(_temp.Root, "test.db"));
        db.Initialize();
        var secrets = new SecretStore(db);
        var target = new StorageTargetDto
        {
            Name = "Old NAS",
            Kind = StorageKind.WebDav,
            Location = "https://dav.example.test/backup/",
            Username = "alice",
            HasPassword = true,
        };
        var job = new JobDto
        {
            Name = "Old job",
            Targets = { target },
        };
        new JobRepository(db).Upsert(job);
        secrets.Set(StorageProviderFactory.LegacyPasswordSecretName(job, target), "legacy-secret");

        var statuses = new JobStatusRegistry();
        var factory = new StorageProviderFactory(secrets);
        var archiver = new SevenZipArchiver();
        var snapshots = new SnapshotManager(new StubSnapshotProvider { Factory = _ => new StubSnapshotSet() });
        var runner = new JobRunner(db, snapshots, archiver, factory, statuses, "7za.exe", _temp.Combine("work"));
        var executor = new JobExecutor(runner, statuses);
        var restore = new RestoreManager(new RestoreEngine(db, factory, archiver, "7za.exe", _temp.Combine("work")));
        var api = new BackupServiceApi(
            db, secrets, factory, statuses, executor, new LogBuffer(), archiver, restore, "7za.exe");

        var storages = await api.GetStoragesAsync();
        Assert.Single(storages);
        Assert.Equal(target.Id, storages[0].Id);
        Assert.Equal("Old NAS", storages[0].Name);
        Assert.True(storages[0].HasPassword);
        Assert.Equal("legacy-secret", secrets.Get(StorageProviderFactory.PasswordSecretName(target)));
    }
}
