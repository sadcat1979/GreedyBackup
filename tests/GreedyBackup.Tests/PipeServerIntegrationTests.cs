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
        Serilog.Log.Logger = new Serilog.LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Sink(logs)
            .CreateLogger();
        var archiver = new SevenZipArchiver();
        var snapshots = new SnapshotManager(new StubSnapshotProvider
        {
            Factory = _ => new StubSnapshotSet(),
        });
        var runner = new JobRunner(_db, snapshots, archiver, storageFactory, statuses, "7za.exe");
        var executor = new JobExecutor(runner, statuses);
        var restoreEngine = new GreedyBackup.Core.Restore.RestoreEngine(
            _db, storageFactory, archiver, "7za.exe", Path.Combine(_temp.Root, "work"));
        var restore = new RestoreManager(restoreEngine);
        var api = new BackupServiceApi(_db, secrets, storageFactory, statuses, executor, logs, archiver, restore, "7za.exe");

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
}
