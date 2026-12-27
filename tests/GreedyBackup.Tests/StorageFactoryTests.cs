using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Data;
using GreedyBackup.Core.Security;
using GreedyBackup.Core.Storage;

namespace GreedyBackup.Tests;

public sealed class StorageFactoryTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly Database _db;
    private readonly StorageProviderFactory _factory;

    public StorageFactoryTests()
    {
        _db = new Database(Path.Combine(_temp.Root, "test.db"));
        _db.Initialize();
        _factory = new StorageProviderFactory(new SecretStore(_db));
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void NormalizeUnc_accepts_backslash_and_slash_forms()
    {
        Assert.Equal(@"\\server\share\dir", StorageProviderFactory.NormalizeUnc(@"\\server\share\dir"));
        Assert.Equal(@"\\server\share\dir", StorageProviderFactory.NormalizeUnc("//server/share/dir"));
    }

    [Fact]
    public void NormalizeUnc_rejects_local_path()
    {
        Assert.Throws<ArgumentException>(() => StorageProviderFactory.NormalizeUnc(@"C:\Backups"));
    }

    [Fact]
    public void SmbConnection_GetShareRoot_extracts_server_and_share()
    {
        Assert.Equal(@"\\server\share", SmbConnection.GetShareRoot(@"\\server\share\folder\sub"));
        Assert.Equal(@"\\files.corp\backup", SmbConnection.GetShareRoot(@"\\files.corp\backup"));
    }

    [Theory]
    [InlineData("ftp://host/dir", false, "ftp://host/dir/")]
    [InlineData("host/dir", false, "ftp://host/dir/")]
    [InlineData("ftp://host/dir", true, "ftps://host/dir/")]
    [InlineData("ftps://host/dir", false, "ftp://host/dir/")]
    public void NormalizeFtpUrl_forces_scheme_by_kind(string input, bool useSsl, string expected)
    {
        var normalized = StorageProviderFactory.NormalizeFtpUrl(input, useSsl);
        Assert.Equal(new Uri(expected), new Uri(normalized));
    }

    [Fact]
    public void Factory_creates_provider_for_every_storage_kind()
    {
        var job = new JobDto { Name = "Test" };
        var targets = new[]
        {
            new StorageTargetDto { Kind = StorageKind.LocalFolder, Location = _temp.Combine("local") },
            new StorageTargetDto { Kind = StorageKind.Smb, Location = @"\\127.0.0.1\share" },
            new StorageTargetDto { Kind = StorageKind.WebDav, Location = "http://127.0.0.1:1/dav/" },
            new StorageTargetDto { Kind = StorageKind.Ftp, Location = "ftp://127.0.0.1:1/" },
            new StorageTargetDto { Kind = StorageKind.Ftps, Location = "ftps://127.0.0.1:1/" },
        };

        foreach (var target in targets)
        {
            using var provider = _factory.Create(job, target);
            Assert.NotNull(provider);
        }
    }

    [Fact]
    public void Factory_uses_stored_password_for_target()
    {
        var job = new JobDto { Name = "Secret" };
        var target = new StorageTargetDto { Kind = StorageKind.WebDav, Location = "http://127.0.0.1:1/dav/", Username = "u", HasPassword = true };
        job.Targets.Add(target);

        var secrets = new SecretStore(_db);
        secrets.Set(StorageProviderFactory.PasswordSecretName(target), "stored-secret");

        Assert.Equal("stored-secret", _factory.GetPassword(job, target));

        target.HasPassword = false;
        Assert.Null(_factory.GetPassword(job, target));
    }

    [Fact]
    public void Factory_falls_back_to_legacy_job_scoped_password()
    {
        var job = new JobDto { Name = "Legacy" };
        var target = new StorageTargetDto
        {
            Kind = StorageKind.WebDav,
            Location = "http://127.0.0.1:1/dav/",
            Username = "u",
            HasPassword = true,
        };
        job.Targets.Add(target);

        var secrets = new SecretStore(_db);
        secrets.Set(StorageProviderFactory.LegacyPasswordSecretName(job, target), "legacy-secret");

        Assert.Equal("legacy-secret", _factory.GetPassword(job, target));
    }
}
