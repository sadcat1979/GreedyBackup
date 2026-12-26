using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Data;
using GreedyBackup.Core.Snapshots;

namespace GreedyBackup.Tests;

public sealed class SnapshotManagerTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Database _db;
    private readonly SnapshotRepository _repo;
    private readonly string _volumeRoot;

    public SnapshotManagerTests()
    {
        _db = new Database(Path.Combine(_dir.Root, "test.db"));
        _db.Initialize();
        _repo = new SnapshotRepository(_db);
        _volumeRoot = SnapshotPathMapper.NormalizeVolumeRoot(
            Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
    }

    private bool VolumeSupported => VolumeInspector.IsSupported(_volumeRoot);

    private StubSnapshotProvider WorkingProvider(string name = "AlphaVSS")
    {
        return new StubSnapshotProvider
        {
            Name = name,
            Factory = _ => new StubSnapshotSet
            {
                VolumeSnapshots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [_volumeRoot] = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy9",
                },
            },
        };
    }

    private SnapshotManager Manager(ISnapshotProvider primary, ISnapshotProvider? fallback = null, bool rights = true)
        => new(
            primary,
            fallback,
            _repo,
            new SnapshotRetryOptions { MaxAttempts = 1, BaseDelay = TimeSpan.FromMilliseconds(1) },
            canCreateSnapshots: () => rights);

    private string SampleSource => _volumeRoot + @"Users\Test\data.txt";

    [Fact]
    public void Never_returns_inactive_session_without_calling_provider()
    {
        var provider = WorkingProvider();
        using var session = Manager(provider).Create("job", VssMode.Never, new[] { SampleSource });

        Assert.False(session.IsActive);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(SampleSource, session.MapPath(SampleSource));
    }

    [Fact]
    public void Always_creates_snapshot_and_maps_paths()
    {
        if (!VolumeSupported)
        {
            return;
        }

        var provider = WorkingProvider();
        using var session = Manager(provider).Create("job", VssMode.Always, new[] { SampleSource });

        Assert.True(session.IsActive);
        Assert.Equal("AlphaVSS", session.ProviderName);
        Assert.Equal(
            @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy9\Users\Test\data.txt",
            session.MapPath(SampleSource));
        Assert.Equal(new[] { _volumeRoot }, provider.LastVolumes);
    }

    [Fact]
    public void Always_throws_when_provider_fails_and_no_fallback()
    {
        if (!VolumeSupported)
        {
            return;
        }

        var provider = new StubSnapshotProvider { FailWith = new SnapshotException("vss down") };
        var manager = Manager(provider);

        Assert.Throws<SnapshotException>(() =>
            manager.Create("job", VssMode.Always, new[] { SampleSource }));
    }

    [Fact]
    public void Auto_falls_back_to_direct_reads_with_warning_when_provider_fails()
    {
        if (!VolumeSupported)
        {
            return;
        }

        var provider = new StubSnapshotProvider { FailWith = new SnapshotException("vss down") };
        using var session = Manager(provider).Create("job", VssMode.Auto, new[] { SampleSource });

        Assert.False(session.IsActive);
        Assert.Contains(session.Warnings, w => w.Contains("vss down", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(SampleSource, session.MapPath(SampleSource));
    }

    [Fact]
    public void Always_uses_fallback_provider_when_primary_fails()
    {
        if (!VolumeSupported)
        {
            return;
        }

        var primary = new StubSnapshotProvider { FailWith = new SnapshotException("vss down") };
        var fallback = WorkingProvider("WMI");
        using var session = Manager(primary, fallback).Create("job", VssMode.Always, new[] { SampleSource });

        Assert.True(session.IsActive);
        Assert.Equal("WMI", session.ProviderName);
        Assert.Equal(1, primary.CallCount);
        Assert.Equal(1, fallback.CallCount);
    }

    [Fact]
    public void Unc_sources_are_not_snapshotted_and_produce_warning()
    {
        var provider = WorkingProvider();
        using var session = Manager(provider).Create("job", VssMode.Always, new[] { @"\\server\share\docs" });

        Assert.False(session.IsActive);
        Assert.Equal(0, provider.CallCount);
        Assert.Contains(session.Warnings, w => w.Contains("VSS is not applied", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Missing_rights_follow_auto_or_always_mode()
    {
        if (!VolumeSupported)
        {
            return;
        }

        var provider = WorkingProvider();

        using (var auto = Manager(provider, rights: false).Create("job", VssMode.Auto, new[] { SampleSource }))
        {
            Assert.False(auto.IsActive);
            Assert.Contains(auto.Warnings, w => w.Contains("SeBackupPrivilege", StringComparison.OrdinalIgnoreCase));
        }

        Assert.Throws<SnapshotException>(() =>
            Manager(provider, rights: false).Create("job", VssMode.Always, new[] { SampleSource }));
        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public void Dispose_releases_snapshot_and_removes_tracking_record()
    {
        if (!VolumeSupported)
        {
            return;
        }

        StubSnapshotSet? created = null;
        var provider = new StubSnapshotProvider
        {
            Name = "AlphaVSS",
            Factory = _ => created = new StubSnapshotSet
            {
                VolumeSnapshots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [_volumeRoot] = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy9",
                },
            },
        };

        var session = Manager(provider).Create("job-1", VssMode.Always, new[] { SampleSource });
        Assert.Single(_repo.GetAll());

        session.Dispose();
        session.Dispose(); // idempotent

        Assert.NotNull(created);
        Assert.True(created!.Disposed);
        Assert.Equal(1, created.DisposeCount);
        Assert.Empty(_repo.GetAll());
    }

    [Fact]
    public void Volume_snapshot_is_created_only_once_for_multiple_sources_on_same_volume()
    {
        if (!VolumeSupported)
        {
            return;
        }

        var provider = WorkingProvider();
        var second = _volumeRoot + @"Users\Test\other.txt";
        using var session = Manager(provider).Create("job", VssMode.Always, new[] { SampleSource, second });

        Assert.True(session.IsActive);
        Assert.Single(provider.LastVolumes);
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
