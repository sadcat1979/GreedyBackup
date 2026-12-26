using GreedyBackup.Core.Storage;

namespace GreedyBackup.Tests;

public sealed class FtpStorageTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FakeFtpServer _server = new();

    public void Dispose()
    {
        _server.Dispose();
        _temp.Dispose();
    }

    private FtpStorageProvider CreateProvider(string? user = "ftpuser", string? password = "ftppass")
        => new(_server.BaseUrl, username: user, password: password, useSsl: false, usePassive: true,
            retryCount: 1, retryDelay: TimeSpan.FromMilliseconds(10));

    [Fact]
    public async Task Upload_renames_temporary_file_to_final_name()
    {
        var source = _temp.Write("archive.7z", "ftp-payload");
        using var provider = CreateProvider();

        await provider.UploadAsync(source, "job/20260101/archive.7z", null, CancellationToken.None);

        Assert.True(_server.Files.ContainsKey("/job/20260101/archive.7z"));
        Assert.False(_server.Files.ContainsKey("/job/20260101/archive.7z.gbtmp"));
        Assert.Equal("ftp-payload", System.Text.Encoding.UTF8.GetString(_server.Files["/job/20260101/archive.7z"]));
        Assert.Equal("ftpuser", _server.LastUser);
        Assert.Equal("ftppass", _server.LastPassword);
    }

    [Fact]
    public async Task Download_returns_uploaded_content()
    {
        var source = _temp.Write("archive.7z", "roundtrip-ftp");
        using var provider = CreateProvider();

        await provider.UploadAsync(source, "dir/file.7z", null, CancellationToken.None);
        var restored = _temp.Combine("restored.7z");
        await provider.DownloadAsync("dir/file.7z", restored, null, CancellationToken.None);

        Assert.Equal("roundtrip-ftp", File.ReadAllText(restored));
    }

    [Fact]
    public async Task Exists_and_Delete_work()
    {
        var source = _temp.Write("a.7z", "abc");
        using var provider = CreateProvider();

        Assert.False(await provider.ExistsAsync("a.7z", CancellationToken.None));
        await provider.UploadAsync(source, "a.7z", null, CancellationToken.None);
        Assert.True(await provider.ExistsAsync("a.7z", CancellationToken.None));

        await provider.DeleteAsync("a.7z", CancellationToken.None);
        Assert.False(await provider.ExistsAsync("a.7z", CancellationToken.None));

        // Deleting a missing file must not throw.
        await provider.DeleteAsync("a.7z", CancellationToken.None);
    }

    [Fact]
    public async Task List_returns_files_in_folder()
    {
        var a = _temp.Write("a.7z", "a");
        var b = _temp.Write("b.7z", "bb");
        using var provider = CreateProvider();

        await provider.UploadAsync(a, "job/a.7z", null, CancellationToken.None);
        await provider.UploadAsync(b, "job/b.7z", null, CancellationToken.None);

        var items = await provider.ListAsync("job", CancellationToken.None);

        Assert.Equal(2, items.Count);
        Assert.Contains(items, i => i.Key == "job/a.7z" && i.Size == 1);
        Assert.Contains(items, i => i.Key == "job/b.7z" && i.Size == 2);
    }

    [Fact]
    public async Task Upload_works_with_anonymous_login_and_nested_folder()
    {
        var source = _temp.Write("archive.7z", "anon-payload");
        using var provider = CreateProvider(user: null, password: null);

        await provider.UploadAsync(source, "job/20260101/archive.7z", null, CancellationToken.None);

        Assert.True(_server.Files.ContainsKey("/job/20260101/archive.7z"));
        Assert.Equal("anonymous", _server.LastUser);
    }

    [Fact]
    public async Task TestConnection_reports_success()
    {
        using var provider = CreateProvider();

        var result = await provider.TestConnectionAsync(CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.LatencyMs);
        Assert.DoesNotContain(_server.Files.Keys, k => k.Contains(".gbprobe-"));
    }
}
