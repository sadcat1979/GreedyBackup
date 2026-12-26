using GreedyBackup.Core.Storage;

namespace GreedyBackup.Tests;

public sealed class WebDavStorageTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FakeWebDavServer _server = new();

    public void Dispose()
    {
        _server.Dispose();
        _temp.Dispose();
    }

    private WebDavStorageProvider CreateProvider(string? user = null, string? password = null)
        => new(_server.BaseUrl, username: user, password: password, retryCount: 1, retryDelay: TimeSpan.FromMilliseconds(10));

    [Fact]
    public async Task Upload_uses_temporary_name_and_move()
    {
        var source = _temp.Write("archive.7z", "payload");
        using var provider = CreateProvider();

        await provider.UploadAsync(source, "job1/20260101/archive.7z", null, CancellationToken.None);

        Assert.True(await provider.ExistsAsync("job1/20260101/archive.7z", CancellationToken.None));
        Assert.False(_server.Files.ContainsKey("/dav/job1/20260101/archive.7z.gbtmp"));
        Assert.Equal("payload", System.Text.Encoding.UTF8.GetString(_server.Files["/dav/job1/20260101/archive.7z"]));
    }

    [Fact]
    public async Task Download_returns_uploaded_content()
    {
        var source = _temp.Write("archive.7z", "roundtrip-data");
        using var provider = CreateProvider();

        await provider.UploadAsync(source, "dir/file.7z", null, CancellationToken.None);
        var restored = _temp.Combine("restored.7z");
        await provider.DownloadAsync("dir/file.7z", restored, null, CancellationToken.None);

        Assert.Equal("roundtrip-data", File.ReadAllText(restored));
    }

    [Fact]
    public async Task List_walks_nested_folders()
    {
        var a = _temp.Write("a.7z", "a");
        var b = _temp.Write("b.7z", "bb");
        using var provider = CreateProvider();

        await provider.UploadAsync(a, "job/root.7z", null, CancellationToken.None);
        await provider.UploadAsync(b, "job/sub/nested.7z", null, CancellationToken.None);

        var items = await provider.ListAsync("job", CancellationToken.None);

        var keys = items.Select(i => i.Key).OrderBy(k => k).ToList();
        Assert.Contains("job/root.7z", keys);
        Assert.Contains("job/sub/nested.7z", keys);
        Assert.Equal(2, items.Single(i => i.Key == "job/sub/nested.7z").Size);
    }

    [Fact]
    public async Task Delete_removes_file_and_is_idempotent()
    {
        var source = _temp.Write("a.7z", "a");
        using var provider = CreateProvider();

        await provider.UploadAsync(source, "job/a.7z", null, CancellationToken.None);
        await provider.DeleteAsync("job/a.7z", CancellationToken.None);
        await provider.DeleteAsync("job/a.7z", CancellationToken.None);

        Assert.False(await provider.ExistsAsync("job/a.7z", CancellationToken.None));
    }

    [Fact]
    public async Task TestConnection_reports_success_and_removes_probe()
    {
        using var provider = CreateProvider();

        var result = await provider.TestConnectionAsync(CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.LatencyMs);
        Assert.DoesNotContain(_server.Files.Keys, k => k.Contains(".gbprobe-"));
    }

    [Fact]
    public async Task Credentials_are_sent_in_authorization_header()
    {
        var source = _temp.Write("a.7z", "a");
        using var provider = CreateProvider("alice", "secret");

        await provider.UploadAsync(source, "a.7z", null, CancellationToken.None);

        Assert.StartsWith("Basic ", _server.LastAuthorization);
        var decoded = System.Text.Encoding.UTF8.GetString(
            Convert.FromBase64String(_server.LastAuthorization!["Basic ".Length..]));
        Assert.Equal("alice:secret", decoded);
    }

    [Fact]
    public async Task Upload_reports_progress()
    {
        var source = _temp.Combine("big.bin");
        File.WriteAllBytes(source, new byte[200_000]);
        using var provider = CreateProvider();
        var reports = new List<double>();

        await provider.UploadAsync(source, "big.bin", new DelegateProgress<double>(reports.Add), CancellationToken.None);

        Assert.NotEmpty(reports);
        Assert.Equal(1.0, reports[^1], 3);
    }
}
