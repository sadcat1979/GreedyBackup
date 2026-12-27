using System.IO.Pipes;
using System.Security.Principal;
using GreedyBackup.Service;

namespace GreedyBackup.Tests;

public sealed class PipeAclAccessTests
{
    [Fact]
    public async Task PipeAcl_GrantsDirectMemberSidAndRefreshesWhenGroupMembershipChanges()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var currentUserSid = identity.User;
        Assert.NotNull(currentUserSid);
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            // An elevated administrator may connect through the Administrators ACE, which
            // would hide whether the direct member SID and refresh logic actually work.
            return;
        }

        var pipeName = "GreedyBackupAclTest_" + Guid.NewGuid().ToString("N");
        var fakeGroup = "GreedyBackup.Tests.Missing." + Guid.NewGuid().ToString("N");
        var members = new List<SecurityIdentifier>
        {
            new("S-1-5-21-1234567890-1234567890-1234567890-9999"),
        };
        var server = new PipeServer(
            api: null!,
            pipeName: pipeName,
            useAcl: true,
            usersGroupName: fakeGroup,
            groupMemberProvider: _ => members.ToArray(),
            aclRefreshInterval: TimeSpan.FromMilliseconds(100));
        using var cts = new CancellationTokenSource();
        var serverTask = Task.Run(() => server.RunAsync(cts.Token));
        try
        {
            await Task.Delay(250);
            Assert.False(await CanConnectAsync(pipeName), "The dummy member SID must not grant access.");

            // Simulate "grant access": the user is added to the local group while the client
            // continues to run with its old logon token (which does not contain the group SID).
            members.Clear();
            members.Add(currentUserSid!);

            var connected = false;
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                if (await CanConnectAsync(pipeName))
                {
                    connected = true;
                    break;
                }
                await Task.Delay(100);
            }

            Assert.True(
                connected,
                "The service should refresh the pipe ACL and allow the direct member SID without a new sign-in.");
        }
        finally
        {
            cts.Cancel();
            try
            {
                await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // Best-effort shutdown of the test server.
            }
        }
    }

    private static async Task<bool> CanConnectAsync(string pipeName)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(1500);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
