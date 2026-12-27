using System.Runtime.InteropServices;
using System.Security.Principal;

namespace GreedyBackup.ServiceManagement;

/// <summary>
/// Reads the SIDs of direct members of a local Windows group. Used by the service to add
/// explicit per-user ACEs to the named pipe (a newly added group SID appears in a user's
/// logon token only after the next sign-in) and by the client to check access.
/// </summary>
public static class LocalGroupMembership
{
    private const int Level = 2;
    private const int MaxPreferredLength = -1;
    private const int ErrorSuccess = 0;
    private const int ErrorMoreData = 234;

    public static IReadOnlyList<SecurityIdentifier> GetMemberSids(string groupName)
    {
        if (string.IsNullOrWhiteSpace(groupName))
        {
            return Array.Empty<SecurityIdentifier>();
        }

        var result = new List<SecurityIdentifier>();
        IntPtr buffer = IntPtr.Zero;
        try
        {
            var status = NetLocalGroupGetMembers(
                null,
                groupName,
                Level,
                out buffer,
                MaxPreferredLength,
                out var entriesRead,
                out _,
                out _);
            if ((status != ErrorSuccess && status != ErrorMoreData) || buffer == IntPtr.Zero)
            {
                return result;
            }

            var size = Marshal.SizeOf<LocalGroupMembersInfo2>();
            for (var i = 0; i < entriesRead; i++)
            {
                var info = Marshal.PtrToStructure<LocalGroupMembersInfo2>(IntPtr.Add(buffer, i * size));
                if (info.Sid == IntPtr.Zero)
                {
                    continue;
                }
                try
                {
                    result.Add(new SecurityIdentifier(info.Sid));
                }
                catch
                {
                    // Skip malformed entries; the rest of the ACL is still usable.
                }
            }
        }
        catch
        {
            // Missing group, insufficient rights or an unsupported platform: no extra SIDs.
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                NetApiBufferFree(buffer);
            }
        }

        return result;
    }

    public static string GetMemberSignature(string groupName)
    {
        try
        {
            return string.Join(
                ";",
                GetMemberSids(groupName)
                    .Select(sid => sid.Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(value => value, StringComparer.Ordinal));
        }
        catch
        {
            return string.Empty;
        }
    }

    public static bool ContainsSid(IEnumerable<SecurityIdentifier> members, SecurityIdentifier sid)
        => members.Any(member => member.Equals(sid));

    [StructLayout(LayoutKind.Sequential)]
    private struct LocalGroupMembersInfo2
    {
        public IntPtr Sid;
        public int SidUsage;
        public IntPtr DomainAndName;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupGetMembers(
        string? serverName,
        string localGroupName,
        int level,
        out IntPtr buffer,
        int preferredMaximumLength,
        out int entriesRead,
        out int totalEntries,
        out IntPtr resumeHandle);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
}
