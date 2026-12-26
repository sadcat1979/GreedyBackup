using GreedyBackup.Core.Data;
using GreedyBackup.Core.Security;

namespace GreedyBackup.Tests;

public sealed class SecretStoreTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly Database _db;

    public SecretStoreTests()
    {
        _db = new Database(Path.Combine(_temp.Root, "test.db"));
        _db.Initialize();
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Set_Get_Remove_roundtrip()
    {
        var store = new SecretStore(_db);

        store.Set("job:1:archive", "s3cret-password");
        Assert.Equal("s3cret-password", store.Get("job:1:archive"));
        Assert.True(store.Has("job:1:archive"));

        store.Set("job:1:archive", "new-password");
        Assert.Equal("new-password", store.Get("job:1:archive"));

        store.Remove("job:1:archive");
        Assert.False(store.Has("job:1:archive"));
        Assert.Null(store.Get("job:1:archive"));
    }

    [Fact]
    public void Secret_is_not_stored_in_plain_text()
    {
        var store = new SecretStore(_db);
        store.Set("token", "PLAINTEXT-VALUE-12345");

        // Check the database file and its WAL (SQLite may keep recent writes in -wal).
        // The -shm/-wal files are transient: SQLite may delete them once the pooled connection
        // is released, so a file listed by GetFiles can vanish before it is opened.
        var checkedFiles = 0;
        foreach (var file in Directory.GetFiles(_temp.Root, "test.db*"))
        {
            byte[] bytes;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException)
            {
                // The sidecar file was removed by SQLite in the meantime.
                continue;
            }

            checkedFiles++;
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            Assert.DoesNotContain("PLAINTEXT-VALUE-12345", text);
        }

        Assert.True(checkedFiles > 0, "The database file was not inspected.");
    }

    [Fact]
    public void Missing_secret_returns_null()
    {
        var store = new SecretStore(_db);
        Assert.Null(store.Get("absent"));
    }
}
