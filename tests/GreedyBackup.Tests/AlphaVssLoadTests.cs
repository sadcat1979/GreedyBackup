using Alphaleonis.Win32.Vss;
using GreedyBackup.Core.Snapshots;

namespace GreedyBackup.Tests;

/// <summary>Verifies that the AlphaVSS native implementation can be loaded on this machine.</summary>
public sealed class AlphaVssLoadTests
{
    [Fact]
    public void Vss_factory_loads_and_respects_privileges()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Loading the factory proves the native AlphaVSS.x64.dll is deployed.
        var factory = VssFactoryProvider.Default.GetVssFactory();
        Assert.NotNull(factory);

        if (!SnapshotPrivileges.CanCreateSnapshots())
        {
            // Without administrator rights or SeBackupPrivilege VSS refuses to create components.
            Assert.Throws<UnauthorizedAccessException>(() => factory.CreateVssBackupComponents());
            return;
        }

        using var backup = factory.CreateVssBackupComponents();
        Assert.NotNull(backup);
    }

    [Fact]
    public void Privilege_probe_does_not_throw()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Must always return a value, never throw, on any account.
        _ = SnapshotPrivileges.IsAdministrator();
        _ = SnapshotPrivileges.TryEnableBackupPrivilege();
        _ = SnapshotPrivileges.CanCreateSnapshots();
    }
}
