using GreedyBackup.Core.Snapshots;

namespace GreedyBackup.Tests;

public sealed class SnapshotPathMapperTests
{
    [Theory]
    [InlineData(@"C:\Users\a.txt", @"C:\")]
    [InlineData(@"c:\data\sub\file.bin", @"C:\")]
    [InlineData(@"\\?\C:\long\path\file.txt", @"C:\")]
    public void TryGetVolumeRoot_returns_drive_root(string path, string expected)
    {
        Assert.True(SnapshotPathMapper.TryGetVolumeRoot(path, out var root));
        Assert.Equal(expected, root);
    }

    [Theory]
    [InlineData(@"\\server\share\file.txt")]
    [InlineData(@"\\?\UNC\server\share\file.txt")]
    [InlineData("relative.txt")]
    public void TryGetVolumeRoot_rejects_unc_and_relative(string path)
    {
        Assert.False(SnapshotPathMapper.TryGetVolumeRoot(path, out _));
    }

    [Fact]
    public void Map_replaces_volume_with_shadow_device()
    {
        const string device = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7";

        var mapped = SnapshotPathMapper.Map(@"C:\", device, @"C:\Users\Test\a.txt");

        Assert.Equal(device + @"\Users\Test\a.txt", mapped);
    }

    [Fact]
    public void Map_handles_volume_root_itself()
    {
        const string device = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7";
        var mapped = SnapshotPathMapper.Map(@"C:\", device, @"C:\");
        Assert.Equal(device, mapped);
    }

    [Fact]
    public void Map_rejects_path_from_another_volume()
    {
        Assert.Throws<SnapshotException>(() =>
            SnapshotPathMapper.Map(@"C:\", @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7", @"D:\x.txt"));
    }

    [Theory]
    [InlineData("C:", @"C:\")]
    [InlineData("c:\\", @"C:\")]
    [InlineData(@"\\?\C:\", @"C:\")]
    public void NormalizeVolumeRoot_returns_upper_drive_root(string input, string expected)
    {
        Assert.Equal(expected, SnapshotPathMapper.NormalizeVolumeRoot(input));
    }
}
