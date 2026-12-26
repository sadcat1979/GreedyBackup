using System.ComponentModel;
using System.Runtime.InteropServices;

namespace GreedyBackup.Core.Storage;

/// <summary>
/// Opens an authenticated SMB connection to a UNC share using WNetAddConnection2.
/// The connection is process-wide (mpr.dll), so a service account can reach shares
/// with credentials that differ from the account running the service.
/// </summary>
public sealed class SmbConnection : IDisposable
{
    private const int NoError = 0;
    private const int ErrorSessionCredentialConflict = 1219;

    private readonly string _share;
    private bool _disposed;

    private SmbConnection(string share) => _share = share;

    /// <summary>
    /// Connects to the share that hosts <paramref name="location"/>.
    /// Returns null when no credentials were supplied (the current account is used).
    /// </summary>
    public static SmbConnection? Connect(string location, string? domain, string? username, string? password)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var share = GetShareRoot(location);
        var resource = new NetResource
        {
            dwType = ResourceTypeDisk,
            lpRemoteName = share,
        };

        var user = string.IsNullOrWhiteSpace(domain) ? username : $"{domain}\\{username}";
        var result = WNetAddConnection2(ref resource, password, user, 0);
        if (result == NoError || result == ErrorSessionCredentialConflict)
        {
            // ERROR_SESSION_CREDENTIAL_CONFLICT means an existing connection to the server
            // is already established; operations will use it.
            return new SmbConnection(share);
        }

        throw new IOException($"SMB connection to {share} failed: {new Win32Exception(result).Message} (error {result}).");
    }

    /// <summary>Returns "\\server\share" for a UNC path; throws for non-UNC paths.</summary>
    public static string GetShareRoot(string location)
    {
        if (!location.StartsWith(@"\\", StringComparison.Ordinal))
        {
            throw new ArgumentException($"SMB location must be a UNC path: {location}", nameof(location));
        }

        var parts = location[2..].Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            throw new ArgumentException($"UNC path must include a share name: {location}", nameof(location));
        }
        return $@"\\{parts[0]}\{parts[1]}";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try
        {
            WNetCancelConnection2(_share, 0, true);
        }
        catch
        {
            // Best effort: the connection may still be used by another provider instance.
        }
    }

    private const int ResourceTypeDisk = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public int dwScope;
        public int dwType;
        public int dwDisplayType;
        public int dwUsage;
        public string? lpLocalName;
        public string? lpRemoteName;
        public string? lpComment;
        public string? lpProvider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection2(ref NetResource lpNetResource, string? lpPassword, string? lpUsername, int dwFlags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetCancelConnection2(string lpName, int dwFlags, bool fForce);
}
