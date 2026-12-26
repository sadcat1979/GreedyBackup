using System.Security.Cryptography;
using System.Text;

namespace GreedyBackup.Core.Security;

/// <summary>Protects secrets with DPAPI at machine scope (readable by the service account).</summary>
public static class DpapiProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GreedyBackup.Secrets.v1");

    public static byte[] Protect(string plainText)
    {
        var data = Encoding.UTF8.GetBytes(plainText);
        return ProtectedData.Protect(data, Entropy, DataProtectionScope.LocalMachine);
    }

    public static string Unprotect(byte[] protectedBytes)
    {
        var data = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.LocalMachine);
        return Encoding.UTF8.GetString(data);
    }
}
