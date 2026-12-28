using GreedyBackup.Contracts;
using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Archivers;
using GreedyBackup.Core.Data;
using GreedyBackup.Core.Security;
using GreedyBackup.Core.Snapshots;
using GreedyBackup.Core.Storage;
using GreedyBackup.Service;

namespace GreedyBackup.Tests;

/// <summary>End-to-end RPC test: real Named Pipe server (without ACL) + real client.</summary>
public sealed class PipeServerIntegrationTests : IAsyncLifetime
{
    private readonly TempDir _temp = new();
    private readonly string _pipeName = "GreedyBackupTest_" + Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _cts = new();
    private Database _db = null!;
    private ServiceFileLog _fileLog = null!;
    private PipeServer _server = null!;
    private Task _serverTask = null!;
    private BackupServiceClient _client = null!;

    public async Task InitializeAsync()
    {
        _db = new Database(Path.Combine(_temp.Root, "test.db"));
        _db.Initialize();

        var secrets = new SecretStore(_db);
        var storageFactory = new StorageProviderFactory(secrets);
        var statuses = new JobStatusRegistry();
        var logs = new LogBuffer();
        _fileLog = new ServiceFileLog(Path.Combine(_temp.Root, "service-.log"));
        Serilog.Log.Logger = new Serilog.LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Sink(logs)
            .WriteTo.Sink(_fileLog)
            .CreateLogger();
        var archiver = new SevenZipArchiver();
        var snapshots = new SnapshotManager(new StubSnapshotProvider
        {
            Factory = _ => new StubSnapshotSet(),
        });
        var runner = new JobRunner(_db, snapshots, archiver, storageFactory, statuses, "7za.exe", _temp.Combine("work"));
        var executor = new JobExecutor(runner, statuses);
        var restoreEngine = new GreedyBackup.Core.Restore.RestoreEngine(
            _db, storageFactory, archiver, "7za.exe", Path.Combine(_temp.Root, "work"));
        var restore = new RestoreManager(restoreEngine);
        var api = new BackupServiceApi(_db, secrets, storageFactory, statuses, executor, logs, archiver, restore, "7za.exe", _fileLog);

        _server = new PipeServer(api, _pipeName, useAcl: false);
        _serverTask = Task.Run(() => _server.RunAsync(_cts.Token));
        _client = new BackupServiceClient(_pipeName, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));

        // Give the server loop a moment to create the first pipe instance.
        await Task.Delay(200);
    }

    public async Task DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            await _serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // Best effort shutdown.
        }
        _cts.Dispose();
        _fileLog.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task Save_list_and_delete_job_over_pipe()
    {
        Assert.Empty(await _client.GetJobsAsync());

        var job = new JobDto
        {
            Name = "Documents",
            Sources = { @"C:\Data" },
            Targets = { new StorageTargetDto { Kind = StorageKind.LocalFolder, Location = _temp.Combine("store") } },
        };

        var saved = await _client.SaveJobAsync(job);
        Assert.Equal(job.Id, saved.Id);
        Assert.NotNull(saved.CreatedUtc);

        var jobs = await _client.GetJobsAsync();
        Assert.Single(jobs);
        Assert.Equal("Documents", jobs[0].Name);
        Assert.Single(jobs[0].Targets);

        var statuses = await _client.GetStatusesAsync();
        Assert.Single(statuses);
        Assert.Equal(JobRunState.Idle, statuses[0].State);

        await _client.DeleteJobAsync(job.Id);
        Assert.Empty(await _client.GetJobsAsync());
    }

    [Fact]
    public async Task Archive_password_is_stored_and_reported_as_flag()
    {
        var saved = await _client.SaveJobAsync(new JobDto { Name = "Secret" });
        Assert.False(saved.HasArchivePassword);

        await _client.SetArchivePasswordAsync(saved.Id, "p@ss");

        var reloaded = (await _client.GetJobsAsync()).Single();
        Assert.True(reloaded.HasArchivePassword);

        await _client.SetArchivePasswordAsync(saved.Id, null);
        reloaded = (await _client.GetJobsAsync()).Single();
        Assert.False(reloaded.HasArchivePassword);
    }

    [Fact]
    public async Task Storages_are_managed_separately_and_reused_by_jobs()
    {
        var saved = await _client.SaveStorageAsync(new StorageTargetDto
        {
            Name = "Primary",
            Kind = StorageKind.LocalFolder,
            Location = _temp.Combine("primary"),
        });
        Assert.False(string.IsNullOrEmpty(saved.Id));

        var storages = await _client.GetStoragesAsync();
        Assert.Single(storages);
        Assert.Equal("Primary", storages[0].Name);

        var job = new JobDto
        {
            Name = "Shared",
            Sources = { @"C:\Data" },
            Targets = { new StorageTargetDto { Id = saved.Id } },
        };
        await _client.SaveJobAsync(job);
        var loadedJob = (await _client.GetJobsAsync()).Single();
        Assert.Equal(saved.Id, loadedJob.Targets.Single().Id);
        Assert.Equal(_temp.Combine("primary"), loadedJob.Targets.Single().Location);

        saved.Location = _temp.Combine("moved");
        await _client.SaveStorageAsync(saved);
        loadedJob = (await _client.GetJobsAsync()).Single();
        Assert.Equal(_temp.Combine("moved"), loadedJob.Targets.Single().Location);

        // A destination used by a job cannot be removed until the job releases it.
        await Assert.ThrowsAsync<ServiceException>(() => _client.DeleteStorageAsync(saved.Id));
        loadedJob.Targets.Clear();
        await _client.SaveJobAsync(loadedJob);
        await _client.DeleteStorageAsync(saved.Id);
        Assert.Empty(await _client.GetStoragesAsync());
    }

    [Fact]
    public async Task Storage_password_is_shared_across_all_job_copies()
    {
        var storage = await _client.SaveStorageAsync(new StorageTargetDto
        {
            Name = "NAS",
            Kind = StorageKind.WebDav,
            Location = "https://dav.example.test/backup/",
            Username = "alice",
        });
        var job = new JobDto
        {
            Name = "Uses NAS",
            Targets = { new StorageTargetDto { Id = storage.Id } },
        };
        await _client.SaveJobAsync(job);
        Assert.False((await _client.GetJobsAsync()).Single().Targets.Single().HasPassword);

        await _client.SetStoragePasswordAsync(storage.Id, "s3cret");
        Assert.True((await _client.GetStoragesAsync()).Single().HasPassword);
        Assert.True((await _client.GetJobsAsync()).Single().Targets.Single().HasPassword);

        await _client.SetStoragePasswordAsync(storage.Id, null);
        Assert.False((await _client.GetStoragesAsync()).Single().HasPassword);
        Assert.False((await _client.GetJobsAsync()).Single().Targets.Single().HasPassword);
    }

    [Fact]
    public async Task TestStorage_reports_success_for_local_folder()
    {
        var result = await _client.TestStorageAsync(new StorageTargetDto
        {
            Kind = StorageKind.LocalFolder,
            Location = _temp.Combine("probe-store"),
        });

        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public async Task Unknown_job_errors_are_returned_to_the_client()
    {
        await Assert.ThrowsAsync<ServiceException>(() => _client.StartJobAsync("missing"));
    }

    [Fact]
    public async Task Logs_are_available_over_pipe()
    {
        await _client.SaveJobAsync(new JobDto { Name = "Logged" });

        var logs = await _client.GetLogsAsync(0, 50, null, null);
        Assert.NotEmpty(logs);
        Assert.Contains(logs, l => l.Message.Contains("Logged", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Clear_logs_empties_the_service_log_buffer()
    {
        await _client.SaveJobAsync(new JobDto { Name = "ClearMe" });
        Assert.NotEmpty(await _client.GetLogsAsync(0, 50, null, null));

        await _client.ClearLogsAsync();

        Assert.Empty(await _client.GetLogsAsync(0, 50, null, null));
        Assert.Empty(Directory.GetFiles(_temp.Root, "service-*.log"));
    }

    [Fact]
    public async Task Work_directory_setting_roundtrips_over_pipe()
    {
        var initial = await _client.GetSettingsAsync();
        Assert.Equal(initial.DefaultWorkDirectory, initial.WorkDirectory);

        var custom = _temp.Combine("archiver-temp");
        var saved = await _client.SetWorkDirectoryAsync(custom);

        Assert.Equal(custom, saved.WorkDirectory);
        Assert.True(Directory.Exists(custom));
        Assert.Equal(custom, (await _client.GetSettingsAsync()).WorkDirectory);

        var reset = await _client.SetWorkDirectoryAsync(null);
        Assert.Equal(initial.DefaultWorkDirectory, reset.WorkDirectory);
        Assert.Equal(initial.DefaultWorkDirectory, (await _client.GetSettingsAsync()).WorkDirectory);
    }

    [Fact]
    public async Task Work_directory_rejects_relative_paths()
    {
        await Assert.ThrowsAsync<ServiceException>(() => _client.SetWorkDirectoryAsync("relative-temp"));
    }
}
