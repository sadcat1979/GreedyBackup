using GreedyBackup.Core.Storage;

namespace GreedyBackup.Tests;

public sealed class LocalFolderStorageTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Upload_Download_List_Exists_Delete_roundtrip()
    {
        var root = _temp.Combine("store");
        var source = _temp.Write("source/archive.7z", "payload");
        using var provider = new LocalFolderStorageProvider(root);

        await provider.UploadAsync(source, "job1/20260101/archive.7z", null, CancellationToken.None);

        Assert.True(await provider.ExistsAsync("job1/20260101/archive.7z", CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(root, "job1", "20260101", "archive.7z.gbtmp")));

        var items = await provider.ListAsync("job1", CancellationToken.None);
        Assert.Single(items);
        Assert.Equal("job1/20260101/archive.7z", items[0].Key);
        Assert.Equal(7, items[0].Size);

        var restored = _temp.Combine("restored.7z");
        await provider.DownloadAsync("job1/20260101/archive.7z", restored, null, CancellationToken.None);
        Assert.Equal("payload", File.ReadAllText(restored));

        await provider.DeleteAsync("job1/20260101/archive.7z", CancellationToken.None);
        Assert.False(await provider.ExistsAsync("job1/20260101/archive.7z", CancellationToken.None));
    }

    [Fact]
    public async Task Upload_overwrites_existing_file()
    {
        var root = _temp.Combine("store");
        var first = _temp.Write("v1.7z", "one");
        var second = _temp.Write("v2.7z", "two");
        using var provider = new LocalFolderStorageProvider(root);

        await provider.UploadAsync(first, "a.7z", null, CancellationToken.None);
        await provider.UploadAsync(second, "a.7z", null, CancellationToken.None);

        Assert.Equal("two", File.ReadAllText(Path.Combine(root, "a.7z")));
    }

    [Fact]
    public async Task Upload_rejects_key_escaping_root()
    {
        var root = _temp.Combine("store");
        var source = _temp.Write("x.7z", "x");
        using var provider = new LocalFolderStorageProvider(root);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.UploadAsync(source, "../evil.7z", null, CancellationToken.None));
    }

    [Fact]
    public async Task TestConnection_creates_folder_and_reports_success()
    {
        var root = _temp.Combine("new-store");
        using var provider = new LocalFolderStorageProvider(root);

        var result = await provider.TestConnectionAsync(CancellationToken.None);

        Assert.True(result.Success);
        Assert.True(Directory.Exists(root));
        Assert.NotNull(result.LatencyMs);
    }

    [Fact]
    public async Task Upload_reports_progress()
    {
        var root = _temp.Combine("store");
        var source = _temp.Combine("big.bin");
        File.WriteAllBytes(source, new byte[300_000]);
        using var provider = new LocalFolderStorageProvider(root);
        var reports = new List<double>();
        var progress = new DelegateProgress<double>(reports.Add);

        await provider.UploadAsync(source, "big.bin", progress, CancellationToken.None);

        Assert.NotEmpty(reports);
        Assert.Equal(1.0, reports[^1], 3);
    }
}
