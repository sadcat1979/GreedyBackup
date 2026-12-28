using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Archivers;
using GreedyBackup.Core.Data;
using GreedyBackup.Core.Security;
using GreedyBackup.Core.Snapshots;
using GreedyBackup.Core.Storage;
using GreedyBackup.Service;

namespace GreedyBackup.Tests;

/// <summary>
/// End-to-end job run: scan -> 7-Zip archive -> verify -> upload -> manifest -> retention.
/// Requires the real 7za.exe; skipped when the binary is not available.
/// </summary>
public sealed class JobRunnerIntegrationTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly string? _sevenZip = SevenZipLocator.Find();
    private readonly Database _db;
    private readonly JobRepository _jobs;
    private readonly BackupPointRepository _points;

    public JobRunnerIntegrationTests()
    {
        _db = new Database(Path.Combine(_temp.Root, "test.db"));
        _db.Initialize();
        _jobs = new JobRepository(_db);
        _points = new BackupPointRepository(_db);
    }

    public void Dispose() => _temp.Dispose();

    private JobRunner CreateRunner(JobStatusRegistry statuses, StorageProviderFactory? factory = null)
    {
        var secrets = new SecretStore(_db);
        factory ??= new StorageProviderFactory(secrets);
        var snapshots = new SnapshotManager(new StubSnapshotProvider { Factory = _ => new StubSnapshotSet() });
        return new JobRunner(_db, snapshots, new SevenZipArchiver(), factory, statuses, _sevenZip!, _temp.Combine("work"));
    }

    [Fact]
    public async Task Backup_is_uploaded_to_every_target_and_retention_cleans_all_of_them()
    {
        if (_sevenZip is null) return;

        using var webDav = new FakeWebDavServer();
        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");
        var localTarget = _temp.Combine("target");

        var job = new JobDto
        {
            Name = "MultiTarget",
            Type = BackupType.Full,
            VssMode = VssMode.Never,
            KeepChains = 1,
            Sources = { source },
            Targets =
            {
                new StorageTargetDto { Name = "Local", Kind = StorageKind.LocalFolder, Location = localTarget },
                new StorageTargetDto { Name = "WebDAV", Kind = StorageKind.WebDav, Location = webDav.BaseUrl },
            },
        };
        _jobs.Upsert(job);

        var runner = CreateRunner(new JobStatusRegistry());
        Assert.Equal(JobRunState.Completed, await runner.RunAsync(job.Id, CancellationToken.None));

        var first = _points.GetByJob(job.Id).Single();
        var localArchive = Path.Combine(localTarget, first.ArchiveKey!.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(localArchive), "Local target must contain the archive.");
        Assert.Contains(webDav.Files.Keys, k => k.EndsWith(Path.GetFileName(first.ArchiveKey), StringComparison.OrdinalIgnoreCase));

        // Second run triggers retention of the first chain on every target.
        Assert.Equal(JobRunState.Completed, await runner.RunAsync(job.Id, CancellationToken.None));
        var remaining = _points.GetByJob(job.Id).Single();
        Assert.NotEqual(first.Id, remaining.Id);
        Assert.False(File.Exists(localArchive), "Old archive must be removed from the local target.");
        Assert.DoesNotContain(webDav.Files.Keys, k => k.Contains(Path.GetFileName(first.ArchiveKey), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Backup_uploaded_to_ftp_target()
    {
        if (_sevenZip is null) return;

        using var ftp = new FakeFtpServer();
        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");

        var job = new JobDto
        {
            Name = "FtpTarget",
            Type = BackupType.Full,
            VssMode = VssMode.Never,
            Sources = { source },
            Targets = { new StorageTargetDto { Name = "FTP", Kind = StorageKind.Ftp, Location = ftp.BaseUrl } },
        };
        _jobs.Upsert(job);

        var runner = CreateRunner(new JobStatusRegistry());
        var state = await runner.RunAsync(job.Id, CancellationToken.None);
        var point = _points.GetByJob(job.Id).Single();
        Assert.True(state == JobRunState.Completed, point.Error + " | " + string.Join(" | ", ftp.Commands));
        Assert.NotNull(point.ArchiveKey);
        Assert.Contains(ftp.Files.Keys, k => k.EndsWith(Path.GetFileName(point.ArchiveKey), StringComparison.OrdinalIgnoreCase));
    }

    private JobDto CreateJob(string sourceDir, string targetDir, int volumeSizeMb = 0, int keepChains = 0)
    {
        var job = new JobDto
        {
            Name = "Docs",
            Type = BackupType.Full,
            VssMode = VssMode.Never,
            VerifyAfterBackup = true,
            VolumeSizeMb = volumeSizeMb,
            KeepChains = keepChains,
            Sources = { sourceDir },
            Targets = { new StorageTargetDto { Kind = StorageKind.LocalFolder, Location = targetDir, Name = "Local" } },
            Schedule = new ScheduleDto { Kind = ScheduleKind.Daily, Time = new TimeOnly(2, 0) },
        };
        _jobs.Upsert(job);
        return job;
    }

    [Fact]
    public async Task Full_backup_creates_archive_manifest_and_point()
    {
        if (_sevenZip is null) return;

        var source = _temp.Combine("source");
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");
        File.WriteAllText(Path.Combine(source, "sub", "b.txt"), "beta");
        var target = _temp.Combine("target");

        var job = CreateJob(source, target);
        var statuses = new JobStatusRegistry();
        var runner = CreateRunner(statuses);

        var state = await runner.RunAsync(job.Id, CancellationToken.None);

        Assert.True(state == JobRunState.Completed, statuses.Get(job.Id).LastError);

        var point = Assert.Single(_points.GetByJob(job.Id));
        Assert.Equal("Completed", point.Status);
        Assert.Equal(BackupType.Full, point.Type);
        Assert.Equal(2, point.FileCount);
        Assert.NotNull(point.ArchiveKey);
        var expectedKey = $"Docs_{point.StartedUtc.ToLocalTime():yyyyMMdd-HHmmss}.7z";
        Assert.Equal(expectedKey, point.ArchiveKey);
        Assert.DoesNotContain('/', point.ArchiveKey);
        Assert.True(point.ArchiveSize > 0);
        Assert.Single(point.ArchiveParts);

        var archivePath = Path.Combine(target, point.ArchiveKey!.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(archivePath), archivePath);

        var manifest = _points.GetManifest(point.Id);
        Assert.Equal(2, manifest.Count);
        Assert.Contains(manifest, m => m.Path.EndsWith("a.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(manifest, m => m.Path.EndsWith(Path.Combine("sub", "b.txt"), StringComparison.OrdinalIgnoreCase));

        Assert.Equal(JobRunState.Completed, statuses.Get(job.Id).State);
        Assert.Equal(100, statuses.Get(job.Id).ProgressPercent);
    }

    [Fact]
    public void Archive_key_uses_job_name_and_local_start_time()
    {
        var started = new DateTimeOffset(2026, 12, 28, 6, 29, 35, TimeSpan.Zero);
        var stamp = started.ToLocalTime().ToString("yyyyMMdd-HHmmss");

        Assert.Equal($"НовоеЗадание1_{stamp}.7z", JobRunner.BuildArchiveKey("НовоеЗадание1", started, 0, 1));
        Assert.Equal($"НовоеЗадание1_{stamp}.7z.002", JobRunner.BuildArchiveKey("НовоеЗадание1", started, 1, 2));
        Assert.Equal($"НовоеЗадание1_{stamp}-2.7z", JobRunner.BuildArchiveKey("НовоеЗадание1", started, 0, 1, 2));
        Assert.Equal($"A_B_{stamp}.7z", JobRunner.BuildArchiveKey("A B", started, 0, 1));
    }

    [Fact]
    public async Task Configured_work_directory_is_used_for_the_archive()
    {
        if (_sevenZip is null) return;

        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");
        var target = _temp.Combine("target");
        var customWork = _temp.Combine("custom-archiver-temp");
        ServiceSettings.SetWorkDirectory(_db, customWork);
        var job = CreateJob(source, target);
        var runner = new JobRunner(
            _db,
            new SnapshotManager(new StubSnapshotProvider { Factory = _ => new StubSnapshotSet() }),
            new SevenZipArchiver(),
            new StorageProviderFactory(new SecretStore(_db)),
            new JobStatusRegistry(),
            _sevenZip!);

        var state = await runner.RunAsync(job.Id, CancellationToken.None);

        Assert.Equal(JobRunState.Completed, state);
        Assert.True(Directory.Exists(customWork), "Configured work directory must be created and used.");
        Assert.Empty(Directory.GetFiles(customWork));
    }

    [Fact]
    public async Task Incremental_backup_archives_only_changed_files()
    {
        if (_sevenZip is null) return;

        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        var a = Path.Combine(source, "a.txt");
        var b = Path.Combine(source, "b.txt");
        var c = Path.Combine(source, "c.txt");
        File.WriteAllText(a, "alpha");
        File.WriteAllText(b, "beta");
        File.WriteAllText(c, "gamma");
        var target = _temp.Combine("target");

        var job = CreateJob(source, target);
        job.Type = BackupType.Incremental;
        _jobs.Upsert(job);

        var runner = CreateRunner(new JobStatusRegistry());
        Assert.Equal(JobRunState.Completed, await runner.RunAsync(job.Id, CancellationToken.None));

        // First run has no chain, so the planner must choose Full.
        var first = _points.GetByJob(job.Id).Single();
        Assert.Equal(BackupType.Full, first.Type);

        // Change: modify a, delete c, add d. b stays unchanged.
        File.WriteAllText(a, "alpha-changed");
        File.Delete(c);
        File.WriteAllText(Path.Combine(source, "d.txt"), "delta");

        Assert.Equal(JobRunState.Completed, await runner.RunAsync(job.Id, CancellationToken.None));

        var points = _points.GetByJob(job.Id);
        Assert.Equal(2, points.Count);
        var second = points.First(p => p.Id != first.Id);
        Assert.Equal(BackupType.Incremental, second.Type);
        Assert.Equal(first.Id, second.ParentId);
        Assert.Equal(2, second.FileCount); // a (modified) + d (added); deleted c is manifest-only

        var manifest = _points.GetManifest(second.Id);
        Assert.Contains(manifest, m => m.ChangeKind == "Modified" && m.Path.EndsWith("a.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(manifest, m => m.ChangeKind == "Deleted" && m.Path.EndsWith("c.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(manifest, m => m.ChangeKind == "Added" && m.Path.EndsWith("d.txt", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(manifest, m => m.Path.EndsWith("b.txt", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Split_archive_uploads_every_volume()
    {
        if (_sevenZip is null) return;

        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        // ~3 MB of incompressible data forces at least two 1 MB volumes.
        var random = new Random(1234);
        var data = new byte[3 * 1024 * 1024];
        random.NextBytes(data);
        File.WriteAllBytes(Path.Combine(source, "big.bin"), data);
        var target = _temp.Combine("target");

        var job = CreateJob(source, target, volumeSizeMb: 1);
        var runner = CreateRunner(new JobStatusRegistry());

        Assert.Equal(JobRunState.Completed, await runner.RunAsync(job.Id, CancellationToken.None));

        var point = _points.GetByJob(job.Id).Single();
        Assert.True(point.ArchiveParts.Count >= 2, $"Expected multiple parts, got {point.ArchiveParts.Count}");
        foreach (var part in point.ArchiveParts)
        {
            var path = Path.Combine(target, part.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), path);
        }
    }

    [Fact]
    public async Task Retention_removes_old_chains_and_their_archives()
    {
        if (_sevenZip is null) return;

        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");
        var target = _temp.Combine("target");

        var job = CreateJob(source, target, keepChains: 1);
        var runner = CreateRunner(new JobStatusRegistry());

        Assert.Equal(JobRunState.Completed, await runner.RunAsync(job.Id, CancellationToken.None));
        var first = _points.GetByJob(job.Id).Single();
        var firstArchive = Path.Combine(target, first.ArchiveKey!.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(firstArchive));

        Assert.Equal(JobRunState.Completed, await runner.RunAsync(job.Id, CancellationToken.None));

        var remaining = _points.GetByJob(job.Id);
        Assert.Single(remaining);
        Assert.NotEqual(first.Id, remaining[0].Id);
        Assert.False(File.Exists(firstArchive), "Archive of the removed chain should be deleted.");
    }

    [Fact]
    public async Task Missing_source_produces_warning_not_failure()
    {
        var job = CreateJob(_temp.Combine("does-not-exist"), _temp.Combine("target"));
        var statuses = new JobStatusRegistry();
        var runner = CreateRunner(statuses);

        var state = await runner.RunAsync(job.Id, CancellationToken.None);

        // Nothing to archive: the point is recorded, but the missing source is reported as a warning.
        Assert.Equal(JobRunState.Warning, state);
        var point = _points.GetByJob(job.Id).Single();
        Assert.Equal("Completed", point.Status);
        Assert.Contains("Source not found", point.Error ?? string.Empty);
        Assert.Equal(JobRunState.Warning, statuses.Get(job.Id).State);
    }
}
