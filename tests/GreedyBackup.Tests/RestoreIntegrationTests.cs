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
/// Restore of full and incremental points: chain reconstruction, conflict policies,
/// encrypted and split archives. Requires the real 7za.exe; skipped when unavailable.
/// </summary>
public sealed class RestoreIntegrationTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly string? _sevenZip = SevenZipLocator.Find();
    private readonly Database _db;
    private readonly JobRepository _jobs;
    private readonly BackupPointRepository _points;
    private readonly SecretStore _secrets;

    public RestoreIntegrationTests()
    {
        _db = new Database(Path.Combine(_temp.Root, "test.db"));
        _db.Initialize();
        _jobs = new JobRepository(_db);
        _points = new BackupPointRepository(_db);
        _secrets = new SecretStore(_db);
    }

    public void Dispose() => _temp.Dispose();

    private StorageProviderFactory CreateFactory() => new(_secrets);

    private JobRunner CreateRunner()
    {
        var snapshots = new SnapshotManager(new StubSnapshotProvider { Factory = _ => new StubSnapshotSet() });
        return new JobRunner(
            _db,
            snapshots,
            new SevenZipArchiver(),
            CreateFactory(),
            new JobStatusRegistry(),
            _sevenZip!,
            _temp.Combine("work"));
    }

    private RestoreEngine CreateEngine()
        => new(_db, CreateFactory(), new SevenZipArchiver(), _sevenZip!, _temp.Combine("work"));

    private JobDto CreateJob(string sourceDir, string targetDir, Action<JobDto>? configure = null)
    {
        var job = new JobDto
        {
            Name = "Docs",
            Type = BackupType.Incremental,
            VssMode = VssMode.Never,
            VerifyAfterBackup = true,
            Sources = { sourceDir },
            Targets = { new StorageTargetDto { Kind = StorageKind.LocalFolder, Location = targetDir, Name = "Local" } },
        };
        configure?.Invoke(job);
        _jobs.Upsert(job);
        return job;
    }

    [Fact]
    public async Task Full_and_incremental_points_restore_the_state_at_that_moment()
    {
        if (_sevenZip is null) return;

        var source = _temp.Combine("source");
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        var a = Path.Combine(source, "a.txt");
        var b = Path.Combine(source, "b.txt");
        var c = Path.Combine(source, "c.txt");
        var b2 = Path.Combine(source, "b2.txt");
        File.WriteAllText(a, "alpha-1");
        File.WriteAllText(b, "beta");
        File.WriteAllText(c, "gamma");
        File.WriteAllText(Path.Combine(source, "sub", "s.txt"), "sub");
        var target = _temp.Combine("target");

        var job = CreateJob(source, target);
        var runner = CreateRunner();
        Assert.Equal(JobRunState.Completed, await runner.RunAsync(job.Id, CancellationToken.None));
        var full = _points.GetByJob(job.Id).Single();

        // Incremental changes: modify a, delete c, rename b -> b2, add d.
        File.WriteAllText(a, "alpha-2");
        File.Delete(c);
        File.Move(b, b2);
        File.WriteAllText(Path.Combine(source, "d.txt"), "delta");
        Assert.Equal(JobRunState.Completed, await runner.RunAsync(job.Id, CancellationToken.None));
        var incr = _points.GetByJob(job.Id).First(p => p.Id != full.Id);
        Assert.Equal(BackupType.Incremental, incr.Type);

        var engine = CreateEngine();

        // Point of the incremental: a is new, c and b are gone, b2 and d are present.
        var restoreIncr = _temp.Combine("restore-incr");
        var outcome = await engine.RestoreAsync(new RestoreRequestDto
        {
            JobId = job.Id,
            BackupPointId = incr.Id,
            TargetDirectory = restoreIncr,
            ConflictPolicy = ConflictPolicy.Overwrite,
        });
        var root = Path.Combine(restoreIncr, RestoreEngine.ToTargetRelativePath(source));
        Assert.Equal(4, outcome.TotalFiles);
        Assert.Equal(4, outcome.RestoredFiles);
        Assert.Equal("alpha-2", File.ReadAllText(Path.Combine(root, "a.txt")));
        Assert.False(File.Exists(Path.Combine(root, "c.txt")));
        Assert.False(File.Exists(Path.Combine(root, "b.txt")));
        Assert.Equal("beta", File.ReadAllText(Path.Combine(root, "b2.txt")));
        Assert.Equal("delta", File.ReadAllText(Path.Combine(root, "d.txt")));
        Assert.Equal("sub", File.ReadAllText(Path.Combine(root, "sub", "s.txt")));

        // Point of the full backup: original content, c exists, d does not.
        var restoreFull = _temp.Combine("restore-full");
        outcome = await engine.RestoreAsync(new RestoreRequestDto
        {
            JobId = job.Id,
            BackupPointId = full.Id,
            TargetDirectory = restoreFull,
            ConflictPolicy = ConflictPolicy.Overwrite,
        });
        var rootFull = Path.Combine(restoreFull, RestoreEngine.ToTargetRelativePath(source));
        Assert.Equal(4, outcome.RestoredFiles);
        Assert.Equal("alpha-1", File.ReadAllText(Path.Combine(rootFull, "a.txt")));
        Assert.Equal("gamma", File.ReadAllText(Path.Combine(rootFull, "c.txt")));
        Assert.Equal("beta", File.ReadAllText(Path.Combine(rootFull, "b.txt")));
        Assert.False(File.Exists(Path.Combine(rootFull, "d.txt")));
    }

    [Fact]
    public async Task Restore_only_selected_files_and_conflict_policies()
    {
        if (_sevenZip is null) return;

        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        var a = Path.Combine(source, "a.txt");
        var b = Path.Combine(source, "b.txt");
        File.WriteAllText(a, "new-a");
        File.WriteAllText(b, "beta");
        var target = _temp.Combine("target");

        var job = CreateJob(source, target, j => j.Type = BackupType.Full);
        Assert.Equal(JobRunState.Completed, await CreateRunner().RunAsync(job.Id, CancellationToken.None));
        var point = _points.GetByJob(job.Id).Single();

        var engine = CreateEngine();
        var restoreDir = _temp.Combine("restore");
        var root = Path.Combine(restoreDir, RestoreEngine.ToTargetRelativePath(source));
        Directory.CreateDirectory(root);
        var existing = Path.Combine(root, "a.txt");
        File.WriteAllText(existing, "old-a");

        // Skip: the existing file stays, the other selected file is not restored.
        var outcome = await engine.RestoreAsync(new RestoreRequestDto
        {
            JobId = job.Id,
            BackupPointId = point.Id,
            Files = new List<string> { a },
            TargetDirectory = restoreDir,
            ConflictPolicy = ConflictPolicy.Skip,
        });
        Assert.Equal("old-a", File.ReadAllText(existing));
        Assert.Equal(1, outcome.SkippedFiles);
        Assert.Equal(0, outcome.RestoredFiles);
        Assert.False(File.Exists(Path.Combine(root, "b.txt")));

        // Rename: the existing file stays, the restored copy gets a suffix.
        outcome = await engine.RestoreAsync(new RestoreRequestDto
        {
            JobId = job.Id,
            BackupPointId = point.Id,
            Files = new List<string> { a },
            TargetDirectory = restoreDir,
            ConflictPolicy = ConflictPolicy.Rename,
        });
        Assert.Equal("old-a", File.ReadAllText(existing));
        Assert.Equal("new-a", File.ReadAllText(Path.Combine(root, "a (1).txt")));
        Assert.Equal(1, outcome.RestoredFiles);

        // Overwrite: the existing file is replaced.
        outcome = await engine.RestoreAsync(new RestoreRequestDto
        {
            JobId = job.Id,
            BackupPointId = point.Id,
            Files = new List<string> { a },
            TargetDirectory = restoreDir,
            ConflictPolicy = ConflictPolicy.Overwrite,
        });
        Assert.Equal("new-a", File.ReadAllText(existing));
        Assert.Equal(1, outcome.RestoredFiles);
    }

    [Fact]
    public async Task Encrypted_archive_is_restored_with_stored_password()
    {
        if (_sevenZip is null) return;

        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "secret.txt"), "top secret");
        var target = _temp.Combine("target");

        var job = CreateJob(source, target, j =>
        {
            j.Type = BackupType.Full;
            j.EncryptFileNames = true;
        });
        _secrets.Set(StorageProviderFactory.ArchivePasswordSecretName(job.Id), "P@ssw0rd-123!");

        Assert.Equal(JobRunState.Completed, await CreateRunner().RunAsync(job.Id, CancellationToken.None));
        var point = _points.GetByJob(job.Id).Single();
        Assert.NotNull(point.ArchiveKey);

        var engine = CreateEngine();
        var restoreDir = _temp.Combine("restore");
        var outcome = await engine.RestoreAsync(new RestoreRequestDto
        {
            JobId = job.Id,
            BackupPointId = point.Id,
            TargetDirectory = restoreDir,
            ConflictPolicy = ConflictPolicy.Overwrite,
        });
        var restored = Path.Combine(restoreDir, RestoreEngine.ToTargetRelativePath(source), "secret.txt");
        Assert.Equal(1, outcome.RestoredFiles);
        Assert.Equal("top secret", File.ReadAllText(restored));

        // Without the password the extraction must fail instead of silently producing an empty result.
        _secrets.Remove(StorageProviderFactory.ArchivePasswordSecretName(job.Id));
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RestoreAsync(new RestoreRequestDto
        {
            JobId = job.Id,
            BackupPointId = point.Id,
            TargetDirectory = _temp.Combine("restore-nopass"),
            ConflictPolicy = ConflictPolicy.Overwrite,
        }));
        Assert.Contains("extract", failed.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Split_archive_is_restored_completely()
    {
        if (_sevenZip is null) return;

        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        var random = new Random(4321);
        var data = new byte[3 * 1024 * 1024];
        random.NextBytes(data);
        File.WriteAllBytes(Path.Combine(source, "big.bin"), data);
        var target = _temp.Combine("target");

        var job = CreateJob(source, target, j =>
        {
            j.Type = BackupType.Full;
            j.VolumeSizeMb = 1;
        });
        Assert.Equal(JobRunState.Completed, await CreateRunner().RunAsync(job.Id, CancellationToken.None));
        var point = _points.GetByJob(job.Id).Single();
        Assert.True(point.ArchiveParts.Count >= 2, $"Expected multiple parts, got {point.ArchiveParts.Count}");

        var restoreDir = _temp.Combine("restore");
        var outcome = await CreateEngine().RestoreAsync(new RestoreRequestDto
        {
            JobId = job.Id,
            BackupPointId = point.Id,
            TargetDirectory = restoreDir,
            ConflictPolicy = ConflictPolicy.Overwrite,
        });

        var restored = Path.Combine(restoreDir, RestoreEngine.ToTargetRelativePath(source), "big.bin");
        Assert.Equal(1, outcome.RestoredFiles);
        Assert.Equal(data, File.ReadAllBytes(restored));
    }

    [Fact]
    public async Task Restore_to_original_location_recreates_a_deleted_file()
    {
        if (_sevenZip is null) return;

        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        var a = Path.Combine(source, "a.txt");
        File.WriteAllText(a, "original");

        var job = CreateJob(source, _temp.Combine("target"), j => j.Type = BackupType.Full);
        Assert.Equal(JobRunState.Completed, await CreateRunner().RunAsync(job.Id, CancellationToken.None));
        var point = _points.GetByJob(job.Id).Single();

        File.Delete(a);
        Assert.False(File.Exists(a));

        var outcome = await CreateEngine().RestoreAsync(new RestoreRequestDto
        {
            JobId = job.Id,
            BackupPointId = point.Id,
            RestoreToOriginalLocation = true,
            ConflictPolicy = ConflictPolicy.Overwrite,
        });

        Assert.Equal(1, outcome.RestoredFiles);
        Assert.Equal("original", File.ReadAllText(a));
    }

    [Fact]
    public async Task RestoreManager_reports_progress_and_completion()
    {
        if (_sevenZip is null) return;

        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");

        var job = CreateJob(source, _temp.Combine("target"), j => j.Type = BackupType.Full);
        Assert.Equal(JobRunState.Completed, await CreateRunner().RunAsync(job.Id, CancellationToken.None));
        var point = _points.GetByJob(job.Id).Single();

        var manager = new RestoreManager(CreateEngine());
        manager.Start(new RestoreRequestDto
        {
            JobId = job.Id,
            BackupPointId = point.Id,
            TargetDirectory = _temp.Combine("restore"),
            ConflictPolicy = ConflictPolicy.Overwrite,
        });

        await manager.WaitAsync(job.Id);

        var progress = manager.GetProgress(job.Id);
        Assert.True(progress.Completed);
        Assert.False(progress.IsRunning);
        Assert.Null(progress.Error);
        Assert.Equal(100, progress.ProgressPercent);
        Assert.Equal(1, progress.TotalFiles);
        Assert.Equal(1, progress.RestoredFiles);
        Assert.Equal(0, progress.SkippedFiles);
        Assert.Empty(progress.Warnings);
    }

    [Fact]
    public async Task Restore_from_webdav_target_downloads_the_archive()
    {
        if (_sevenZip is null) return;

        using var webDav = new FakeWebDavServer();
        var source = _temp.Combine("source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.txt"), "from-webdav");

        var job = CreateJob(source, _temp.Combine("unused"), j =>
        {
            j.Type = BackupType.Full;
            j.Targets.Clear();
            j.Targets.Add(new StorageTargetDto { Name = "WebDAV", Kind = StorageKind.WebDav, Location = webDav.BaseUrl });
        });
        Assert.Equal(JobRunState.Completed, await CreateRunner().RunAsync(job.Id, CancellationToken.None));
        var point = _points.GetByJob(job.Id).Single();

        var restoreDir = _temp.Combine("restore");
        var outcome = await CreateEngine().RestoreAsync(new RestoreRequestDto
        {
            JobId = job.Id,
            BackupPointId = point.Id,
            TargetDirectory = restoreDir,
            ConflictPolicy = ConflictPolicy.Overwrite,
        });

        var restored = Path.Combine(restoreDir, RestoreEngine.ToTargetRelativePath(source), "a.txt");
        Assert.Equal(1, outcome.RestoredFiles);
        Assert.Equal("from-webdav", File.ReadAllText(restored));
    }

    [Fact]
    public async Task Full_backup_and_restore_support_sources_on_multiple_drives()
    {
        if (_sevenZip is null) return;

        var sourceC = _temp.Combine("source-c");
        Directory.CreateDirectory(sourceC);
        File.WriteAllText(Path.Combine(sourceC, "c.txt"), "content-c");
        var otherRoot = DriveInfo.GetDrives()
            .FirstOrDefault(d => d.IsReady
                && !string.Equals(d.RootDirectory.FullName, Path.GetPathRoot(sourceC), StringComparison.OrdinalIgnoreCase));
        if (otherRoot is null)
        {
            return; // A single-drive machine has no second root to test.
        }

        var otherDir = Path.Combine(otherRoot.RootDirectory.FullName, "GreedyBackupTests_" + Guid.NewGuid().ToString("N"));
        var sourceD = Path.Combine(otherDir, "source-d");
        Directory.CreateDirectory(sourceD);
        File.WriteAllText(Path.Combine(sourceD, "d.txt"), "content-d");
        try
        {
            var job = CreateJob(sourceC, _temp.Combine("target"), j =>
            {
                j.Type = BackupType.Full;
                j.Sources.Add(sourceD);
            });

            Assert.Equal(JobRunState.Completed, await CreateRunner().RunAsync(job.Id, CancellationToken.None));
            var point = _points.GetByJob(job.Id).Single();
            Assert.Equal(ArchivePathLayout.Absolute, point.ArchiveLayout);

            var restoreDir = _temp.Combine("restore-multi");
            var outcome = await CreateEngine().RestoreAsync(new RestoreRequestDto
            {
                JobId = job.Id,
                BackupPointId = point.Id,
                TargetDirectory = restoreDir,
                ConflictPolicy = ConflictPolicy.Overwrite,
            });

            Assert.Equal(2, outcome.TotalFiles);
            Assert.Equal(2, outcome.RestoredFiles);
            Assert.Equal(0, outcome.SkippedFiles);
            Assert.Equal(
                "content-c",
                File.ReadAllText(Path.Combine(restoreDir, RestoreEngine.ToTargetRelativePath(sourceC), "c.txt")));
            Assert.Equal(
                "content-d",
                File.ReadAllText(Path.Combine(restoreDir, RestoreEngine.ToTargetRelativePath(sourceD), "d.txt")));
        }
        finally
        {
            Directory.Delete(otherDir, recursive: true);
        }
    }

    [Fact]
    public async Task Vss_mount_letters_are_recorded_and_restore_translates_original_roots()
    {
        if (_sevenZip is null) return;

        var rootC = SnapshotPathMapper.NormalizeVolumeRoot(Path.GetPathRoot(_temp.Root)!);
        var other = DriveInfo.GetDrives().FirstOrDefault(d =>
            d.IsReady
            && !string.Equals(d.RootDirectory.FullName, rootC, StringComparison.OrdinalIgnoreCase)
            && d.DriveType == DriveType.Fixed
            && string.Equals(d.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase));
        if (other is null) return;
        var rootD = SnapshotPathMapper.NormalizeVolumeRoot(other.RootDirectory.FullName);
        if (!VolumeInspector.IsSupported(rootC) || !VolumeInspector.IsSupported(rootD)) return;

        // Simulate two VSS mounts: C is readable through D:\ and D through C:\.
        // The mirror trees use the same relative paths as the real sources.
        var id = "GreedyBackupTests_" + Guid.NewGuid().ToString("N");
        var parentRel = Path.Combine("Users", Environment.UserName, "AppData", "Local", "Temp", id);
        var sourceC = Path.Combine(rootC, parentRel, "source-c");
        var sourceD = Path.Combine(rootD, parentRel, "source-d");
        var mirrorC = Path.Combine(rootD, parentRel, "source-c");
        var mirrorD = Path.Combine(rootC, parentRel, "source-d");
        Directory.CreateDirectory(sourceC);
        Directory.CreateDirectory(sourceD);
        Directory.CreateDirectory(mirrorC);
        Directory.CreateDirectory(mirrorD);
        File.WriteAllText(Path.Combine(sourceC, "c.txt"), "mirror-c");
        File.WriteAllText(Path.Combine(sourceD, "d.txt"), "mirror-d");
        File.WriteAllText(Path.Combine(mirrorC, "c.txt"), "mirror-c");
        File.WriteAllText(Path.Combine(mirrorD, "d.txt"), "mirror-d");

        try
        {
            var set = new StubSnapshotSet
            {
                VolumeSnapshots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [rootC] = rootD.TrimEnd('\\'),
                    [rootD] = rootC.TrimEnd('\\'),
                },
            };
            var snapshots = new SnapshotManager(
                new StubSnapshotProvider { Factory = _ => set },
                canCreateSnapshots: () => true);
            var runner = new JobRunner(
                _db,
                snapshots,
                new SevenZipArchiver(),
                CreateFactory(),
                new JobStatusRegistry(),
                _sevenZip!,
                _temp.Combine("work"));
            var job = CreateJob(sourceC, _temp.Combine("target"), j =>
            {
                j.Type = BackupType.Full;
                j.VssMode = VssMode.Always;
                j.Sources.Add(sourceD);
            });

            Assert.Equal(JobRunState.Completed, await runner.RunAsync(job.Id, CancellationToken.None));
            var point = _points.GetByJob(job.Id).Single();
            Assert.Equal(ArchivePathLayout.Absolute, point.ArchiveLayout);
            Assert.Equal(rootD, point.ArchiveRoots[rootC]);
            Assert.Equal(rootC, point.ArchiveRoots[rootD]);

            var restoreDir = _temp.Combine("restore-vss-map");
            var outcome = await CreateEngine().RestoreAsync(new RestoreRequestDto
            {
                JobId = job.Id,
                BackupPointId = point.Id,
                TargetDirectory = restoreDir,
                ConflictPolicy = ConflictPolicy.Overwrite,
            });

            Assert.Equal(2, outcome.TotalFiles);
            Assert.Equal(2, outcome.RestoredFiles);
            Assert.Equal(0, outcome.SkippedFiles);
            Assert.Equal(
                "mirror-c",
                File.ReadAllText(Path.Combine(restoreDir, RestoreEngine.ToTargetRelativePath(sourceC), "c.txt")));
            Assert.Equal(
                "mirror-d",
                File.ReadAllText(Path.Combine(restoreDir, RestoreEngine.ToTargetRelativePath(sourceD), "d.txt")));
        }
        finally
        {
            Directory.Delete(Path.Combine(rootC, parentRel), recursive: true);
            Directory.Delete(Path.Combine(rootD, parentRel), recursive: true);
            PruneEmptyParents(Path.GetDirectoryName(Path.Combine(rootC, parentRel))!, rootC);
            PruneEmptyParents(Path.GetDirectoryName(Path.Combine(rootD, parentRel))!, rootD);
        }
    }

    private static void PruneEmptyParents(string directory, string stopAt)
    {
        var stop = Path.GetFullPath(stopAt).TrimEnd('\\');
        var current = Path.GetFullPath(directory).TrimEnd('\\');
        while (!string.Equals(current, stop, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(current) || Directory.EnumerateFileSystemEntries(current).Any())
                {
                    break;
                }
                Directory.Delete(current);
                var parent = Path.GetDirectoryName(current);
                if (parent is null)
                {
                    break;
                }
                current = parent.TrimEnd('\\');
            }
            catch
            {
                break;
            }
        }
    }
}
