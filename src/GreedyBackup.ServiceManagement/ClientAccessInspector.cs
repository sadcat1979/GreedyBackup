using System.Security.Principal;
using GreedyBackup.Contracts;

namespace GreedyBackup.ServiceManagement;

public interface IClientAccessInspector
{
    ClientAccessState GetAccessState();
}

/// <summary>
/// Checks whether the current logon token may open the service pipe: administrators always may,
/// other users need the GreedyBackupUsers group SID in their token or must be a direct member
/// of that group. Direct members are authorized by their own SID in the pipe ACL, so access
/// works immediately after being granted without waiting for the next Windows sign-in.
/// </summary>
public sealed class ClientAccessInspector : IClientAccessInspector
{
    private readonly string _groupName;

    public ClientAccessInspector(string groupName = IpcConstants.UsersGroupName)
    {
        _groupName = groupName;
    }

    public ClientAccessState GetAccessState()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity is null)
            {
                return ClientAccessState.Unknown;
            }

            var principal = new WindowsPrincipal(identity);
            if (principal.IsInRole(WindowsBuiltInRole.Administrator))
            {
                return ClientAccessState.Authorized;
            }

            SecurityIdentifier? groupSid = null;
            try
            {
                groupSid = (SecurityIdentifier)new NTAccount(_groupName).Translate(typeof(SecurityIdentifier));
            }
            catch (IdentityNotMappedException)
            {
                // The group does not exist yet; there can be no direct members either.
            }

            var groups = identity.Groups;
            if (groups is not null && groupSid is not null)
            {
                foreach (IdentityReference group in groups)
                {
                    if (group is SecurityIdentifier groupSidInToken && groupSidInToken.Equals(groupSid))
                    {
                        return ClientAccessState.Authorized;
                    }
                }
            }

            var userSid = identity.User;
            if (userSid is not null
                && LocalGroupMembership.ContainsSid(LocalGroupMembership.GetMemberSids(_groupName), userSid))
            {
                return ClientAccessState.Authorized;
            }
            return ClientAccessState.NotAuthorized;
        }
        catch
        {
            return ClientAccessState.Unknown;
        }
    }
}
