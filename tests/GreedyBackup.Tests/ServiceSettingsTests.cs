using GreedyBackup.Core;
using GreedyBackup.Core.Data;

namespace GreedyBackup.Tests;

public sealed class ServiceSettingsTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly Database _db;

    public ServiceSettingsTests()
    {
        _db = new Database(Path.Combine(_temp.Root, "test.db"));
        _db.Initialize();
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Default_work_directory_comes_from_environment_temp()
    {
        var expected = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(Environment.GetEnvironmentVariable("TEMP")
                             ?? Environment.GetEnvironmentVariable("TMP")
                             ?? Path.GetTempPath()));

        Assert.Equal(expected, AppPaths.WorkDirectory);
        Assert.Equal(expected, ServiceSettings.GetWorkDirectory(_db));
    }

    [Fact]
    public void Custom_work_directory_roundtrips_and_resets_to_default()
    {
        var custom = _temp.Combine("custom-work");

        ServiceSettings.SetWorkDirectory(_db, custom);

        Assert.Equal(custom, ServiceSettings.GetWorkDirectory(_db));
        Assert.Equal(custom, ServiceSettings.Get(_db, ServiceSettings.WorkDirectoryKey));

        ServiceSettings.SetWorkDirectory(_db, null);

        Assert.Equal(AppPaths.WorkDirectory, ServiceSettings.GetWorkDirectory(_db));
    }
}
