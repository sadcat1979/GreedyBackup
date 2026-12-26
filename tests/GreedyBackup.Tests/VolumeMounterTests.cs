using GreedyBackup.Core.Snapshots;

namespace GreedyBackup.Tests;

public sealed class VolumeMounterTests
{
    [Theory]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7", @"\Device\HarddiskVolumeShadowCopy7")]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7\", @"\Device\HarddiskVolumeShadowCopy7")]
    [InlineData(@"\Device\HarddiskVolumeShadowCopy3", @"\Device\HarddiskVolumeShadowCopy3")]
    [InlineData("device\\HarddiskVolumeShadowCopy1", @"\device\HarddiskVolumeShadowCopy1")]
    public void ToRawTarget_strips_globalroot_prefix(string deviceObject, string expected)
    {
        Assert.Equal(expected, SnapshotVolumeMounter.ToRawTarget(deviceObject));
    }
}
