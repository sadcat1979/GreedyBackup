using GreedyBackup.Contracts.Dto;
using GreedyBackup.Core.Security;

namespace GreedyBackup.Core.Storage;

/// <summary>Creates storage providers from job configuration.</summary>
public sealed class StorageProviderFactory
{
    private readonly SecretStore? _secrets;

    public StorageProviderFactory(SecretStore? secrets = null) => _secrets = secrets;

    /// <summary>Secret name for a shared storage destination's password.</summary>
    public static string PasswordSecretName(StorageTargetDto target)
        => $"storage:{target.Id}:password";

    /// <summary>Secret name used by builds that kept passwords inside each job.</summary>
    public static string LegacyPasswordSecretName(JobDto job, StorageTargetDto target)
        => $"job:{job.Id}:target:{target.Id}:password";

    /// <summary>Secret name for the job's archive password.</summary>
    public static string ArchivePasswordSecretName(string jobId) => $"job:{jobId}:archive";

    /// <param name="passwordOverride">Password to use instead of the stored secret (e.g. for a connection test).</param>
    public IStorageProvider Create(JobDto job, StorageTargetDto target, string? passwordOverride = null)
    {
        var retry = Math.Max(1, target.RetryCount);
        var password = passwordOverride ?? GetPassword(job, target);

        return target.Kind switch
        {
            StorageKind.LocalFolder => new LocalFolderStorageProvider(
                target.Location,
                retryCount: retry,
                throttleKbps: target.ThrottleKbps),

            StorageKind.Smb => CreateSmb(target, password, retry),

            StorageKind.WebDav => new WebDavStorageProvider(
                target.Location,
                username: target.Username,
                password: password,
                allowSelfSignedCertificate: target.AllowSelfSignedCertificate,
                certificateThumbprint: target.CertificateThumbprint,
                timeoutSeconds: target.TimeoutSeconds,
                retryCount: retry,
                throttleKbps: target.ThrottleKbps),

            StorageKind.Ftp => new FtpStorageProvider(
                NormalizeFtpUrl(target.Location, useSsl: false),
                username: target.Username,
                password: password,
                useSsl: false,
                usePassive: target.UsePassiveMode,
                timeoutSeconds: target.TimeoutSeconds,
                retryCount: retry,
                throttleKbps: target.ThrottleKbps),

            StorageKind.Ftps => new FtpStorageProvider(
                NormalizeFtpUrl(target.Location, useSsl: true),
                username: target.Username,
                password: password,
                useSsl: true,
                usePassive: target.UsePassiveMode,
                allowSelfSignedCertificate: target.AllowSelfSignedCertificate,
                certificateThumbprint: target.CertificateThumbprint,
                timeoutSeconds: target.TimeoutSeconds,
                retryCount: retry,
                throttleKbps: target.ThrottleKbps),

            _ => throw new NotSupportedException($"Storage kind {target.Kind} is not supported."),
        };
    }

    private static IStorageProvider CreateSmb(StorageTargetDto target, string? password, int retry)
    {
        var location = NormalizeUnc(target.Location);
        if (string.IsNullOrWhiteSpace(target.Username))
        {
            // The service account itself has access to the share.
            return new FileSystemStorageProvider(location, retryCount: retry, throttleKbps: target.ThrottleKbps);
        }

        return new SmbStorageProvider(
            location,
            domain: target.Domain,
            username: target.Username,
            password: password,
            retryCount: retry,
            throttleKbps: target.ThrottleKbps);
    }

    /// <summary>Accepts "\\server\share\path" and "//server/share/path".</summary>
    public static string NormalizeUnc(string location)
    {
        var value = location.Trim().Replace('/', '\\');
        if (value.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return value;
        }
        throw new ArgumentException($"SMB location must be a UNC path (\\\\server\\share): {location}");
    }

    /// <summary>Forces the ftp:// or ftps:// scheme according to the selected storage kind.</summary>
    public static string NormalizeFtpUrl(string location, bool useSsl)
    {
        var value = location.Trim();
        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "ftp://" + value;
        }

        var uri = new Uri(value);
        var port = uri.Port;
        // Keep a non-standard port (e.g. 2121); default FTP/FTPS ports are omitted.
        var keepPort = port != 21 && port != 990 && port != -1;
        var builder = new UriBuilder(uri)
        {
            Scheme = useSsl ? "ftps" : "ftp",
            Port = keepPort ? port : -1,
        };
        var result = builder.Uri.AbsoluteUri;
        if (!result.EndsWith('/'))
        {
            result += "/";
        }
        return result;
    }

    public string? GetPassword(JobDto job, StorageTargetDto target)
    {
        if (_secrets is null || !target.HasPassword)
        {
            return null;
        }
        return _secrets.Get(PasswordSecretName(target))
               ?? (string.IsNullOrEmpty(job.Id) ? null : _secrets.Get(LegacyPasswordSecretName(job, target)));
    }

    public string? GetArchivePassword(string jobId) => _secrets?.Get(ArchivePasswordSecretName(jobId));
}
