using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

#pragma warning disable SYSLIB0014 // FtpWebRequest is obsolete but remains the only built-in FTP client.

namespace GreedyBackup.Core.Storage;

/// <summary>
/// FTP / FTPS storage provider built on FtpWebRequest.
/// Uploads use STOR to a temporary name followed by RENAME.
/// </summary>
public sealed class FtpStorageProvider : IStorageProvider
{
    private static readonly object TlsLock = new();
    private static bool _tlsCallbackInstalled;
    private static bool _allowSelfSigned;
    private static readonly HashSet<string> TrustedThumbprints = new(StringComparer.OrdinalIgnoreCase);

    private readonly Uri _baseUri;
    private readonly NetworkCredential? _credentials;
    private readonly bool _useSsl;
    private readonly bool _usePassive;
    private readonly int _timeoutMs;
    private readonly int _retryCount;
    private readonly TimeSpan _retryDelay;
    private readonly int _throttleKbps;

    public FtpStorageProvider(
        string baseUrl,
        string? username = null,
        string? password = null,
        bool useSsl = false,
        bool usePassive = true,
        bool allowSelfSignedCertificate = false,
        string? certificateThumbprint = null,
        int timeoutSeconds = 60,
        int retryCount = 3,
        TimeSpan? retryDelay = null,
        int throttleKbps = 0)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeFtp && uri.Scheme != Uri.UriSchemeFtps))
        {
            throw new ArgumentException($"FTP URL must start with ftp:// or ftps://: {baseUrl}", nameof(baseUrl));
        }

        _baseUri = uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
        _credentials = string.IsNullOrWhiteSpace(username)
            ? null
            : new NetworkCredential(username, password ?? string.Empty);
        _useSsl = useSsl || uri.Scheme == Uri.UriSchemeFtps;
        _usePassive = usePassive;
        _timeoutMs = Math.Max(5, timeoutSeconds) * 1000;
        _retryCount = Math.Max(1, retryCount);
        _retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(200);
        _throttleKbps = Math.Max(0, throttleKbps);

        if (_useSsl && (allowSelfSignedCertificate || !string.IsNullOrWhiteSpace(certificateThumbprint)))
        {
            EnableCustomTls(allowSelfSignedCertificate, certificateThumbprint);
        }
    }

    /// <summary>
    /// FtpWebRequest has no per-request certificate callback, so the policy is process-wide:
    /// certificates are accepted when valid, when self-signed mode is enabled, or when the
    /// thumbprint is explicitly trusted.
    /// </summary>
    private static void EnableCustomTls(bool allowSelfSigned, string? thumbprint)
    {
        lock (TlsLock)
        {
            _allowSelfSigned |= allowSelfSigned;
            if (!string.IsNullOrWhiteSpace(thumbprint))
            {
                TrustedThumbprints.Add(thumbprint.Replace(" ", string.Empty).Replace(":", string.Empty));
            }
            if (_tlsCallbackInstalled)
            {
                return;
            }
            ServicePointManager.ServerCertificateValidationCallback = ValidateCertificate;
            _tlsCallbackInstalled = true;
        }
    }

    private static bool ValidateCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }
        if (_allowSelfSigned)
        {
            return true;
        }
        if (certificate is X509Certificate2 cert2 && TrustedThumbprints.Contains(cert2.Thumbprint))
        {
            return true;
        }
        return false;
    }

    private Uri Resolve(string key)
    {
        var segments = key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var escaped = string.Join("/", segments.Select(Uri.EscapeDataString));
        return new Uri(_baseUri, escaped);
    }

    private FtpWebRequest CreateRequest(Uri uri, string method)
    {
        var request = (FtpWebRequest)WebRequest.Create(uri);
        request.Method = method;
        request.UseBinary = true;
        request.UsePassive = _usePassive;
        request.EnableSsl = _useSsl;
        request.Timeout = _timeoutMs;
        request.ReadWriteTimeout = _timeoutMs;
        request.KeepAlive = false;
        // A service must not depend on the interactive user's proxy settings.
        request.Proxy = null;
        if (_credentials is not null)
        {
            request.Credentials = _credentials;
        }
        else
        {
            // FtpWebRequest does not accept default network credentials; fall back to anonymous login.
            request.Credentials = new NetworkCredential("anonymous", "anonymous@");
        }
        return request;
    }

    public Task UploadAsync(string localPath, string remoteKey, IProgress<double>? progress, CancellationToken ct)
    {
        return RetryHelper.ExecuteAsync(
            async token =>
            {
                var destination = Resolve(remoteKey);
                var temp = new Uri(destination.AbsoluteUri + ".gbtmp");
                await EnsureDirectoriesAsync(remoteKey).ConfigureAwait(false);
                var length = new FileInfo(localPath).Length;

                var upload = CreateRequest(temp, WebRequestMethods.Ftp.UploadFile);
                await using (var file = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous))
                {
                    var source = new ProgressStream(file, length, progress, _throttleKbps);
                    await using var requestStream = await upload.GetRequestStreamAsync().ConfigureAwait(false);
                    await source.CopyToAsync(requestStream, token).ConfigureAwait(false);
                }
                using (var response = (FtpWebResponse)await upload.GetResponseAsync().ConfigureAwait(false))
                {
                    EnsureSuccess(response, "STOR");
                }

                // Rename the temporary file to its final name (overwrites when the server allows it).
                var rename = CreateRequest(temp, WebRequestMethods.Ftp.Rename);
                rename.RenameTo = destination.AbsolutePath;
                using (var response = (FtpWebResponse)await rename.GetResponseAsync().ConfigureAwait(false))
                {
                    EnsureSuccess(response, "RENAME");
                }
            },
            _retryCount,
            _retryDelay,
            null,
            ct);
    }

    public Task DownloadAsync(string remoteKey, string localPath, IProgress<double>? progress, CancellationToken ct)
    {
        return RetryHelper.ExecuteAsync(
            async token =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
                var size = await GetSizeAsync(Resolve(remoteKey)).ConfigureAwait(false) ?? 0;
                var request = CreateRequest(Resolve(remoteKey), WebRequestMethods.Ftp.DownloadFile);
                using var response = (FtpWebResponse)await request.GetResponseAsync().ConfigureAwait(false);
                await using var input = response.GetResponseStream();
                await using var output = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous);

                var buffer = new byte[1 << 16];
                long copied = 0;
                var throttle = _throttleKbps > 0 ? new ThrottleMeter(_throttleKbps) : null;
                while (true)
                {
                    var read = await input.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    copied += read;
                    if (size > 0)
                    {
                        progress?.Report((double)copied / size);
                    }
                    if (throttle is not null)
                    {
                        await throttle.DelayAsync(read, token).ConfigureAwait(false);
                    }
                }
            },
            _retryCount,
            _retryDelay,
            null,
            ct);
    }

    /// <summary>Creates missing parent folders with MKD; existing folders are ignored.</summary>
    private async Task EnsureDirectoriesAsync(string remoteKey)
    {
        var segments = remoteKey.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length <= 1)
        {
            return;
        }

        var current = string.Empty;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            current = current.Length == 0 ? segments[i] : current + "/" + segments[i];
            try
            {
                var request = CreateRequest(Resolve(current), WebRequestMethods.Ftp.MakeDirectory);
                using var response = (FtpWebResponse)await request.GetResponseAsync().ConfigureAwait(false);
            }
            catch (WebException)
            {
                // The folder already exists (550) or the server refuses MKD; the STOR will report a real failure.
            }
        }
    }

    public Task<IReadOnlyList<StorageItem>> ListAsync(string prefix, CancellationToken ct)
    {
        return RetryHelper.ExecuteAsync<IReadOnlyList<StorageItem>>(
            async token =>
            {
                var items = new List<StorageItem>();
                var normalizedPrefix = prefix.Replace('\\', '/').Trim('/');
                await ListRecursiveAsync(Resolve(normalizedPrefix), normalizedPrefix, items).ConfigureAwait(false);
                return (IReadOnlyList<StorageItem>)items;
            },
            _retryCount,
            _retryDelay,
            null,
            ct);
    }

    private async Task ListRecursiveAsync(Uri folder, string keyPrefix, List<StorageItem> items)
    {
        foreach (var name in await ListNamesAsync(folder).ConfigureAwait(false))
        {
            if (name is "." or "..")
            {
                continue;
            }
            var childKey = string.IsNullOrEmpty(keyPrefix) ? name : $"{keyPrefix}/{name}";
            var childUri = Resolve(childKey);

            var size = await GetSizeAsync(childUri).ConfigureAwait(false);
            if (size is null)
            {
                // SIZE failed: treat the entry as a directory and descend.
                try
                {
                    await ListRecursiveAsync(childUri, childKey, items).ConfigureAwait(false);
                }
                catch (WebException)
                {
                    // Not a directory and SIZE is unsupported: report it as a file of unknown size.
                    items.Add(new StorageItem { Key = childKey });
                }
                continue;
            }

            items.Add(new StorageItem { Key = childKey, Size = size.Value });
        }
    }

    private async Task<IReadOnlyList<string>> ListNamesAsync(Uri folder)
    {
        var request = CreateRequest(folder, WebRequestMethods.Ftp.ListDirectory);
        using var response = (FtpWebResponse)await request.GetResponseAsync().ConfigureAwait(false);
        using var reader = new StreamReader(response.GetResponseStream());
        var text = await reader.ReadToEndAsync().ConfigureAwait(false);
        return text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .Select(line => line.Contains('/') || line.Contains('\\')
                ? line.Split('/', '\\')[^1]
                : line)
            .ToList();
    }

    private async Task<long?> GetSizeAsync(Uri uri)
    {
        try
        {
            var request = CreateRequest(uri, WebRequestMethods.Ftp.GetFileSize);
            using var response = (FtpWebResponse)await request.GetResponseAsync().ConfigureAwait(false);
            return response.ContentLength;
        }
        catch (WebException)
        {
            return null;
        }
    }

    public Task DeleteAsync(string remoteKey, CancellationToken ct)
    {
        return RetryHelper.ExecuteAsync(
            async token =>
            {
                try
                {
                    var request = CreateRequest(Resolve(remoteKey), WebRequestMethods.Ftp.DeleteFile);
                    using var response = (FtpWebResponse)await request.GetResponseAsync().ConfigureAwait(false);
                }
                catch (WebException ex) when (ex.Response is FtpWebResponse { StatusCode: FtpStatusCode.ActionNotTakenFileUnavailable })
                {
                    // Already gone.
                }
            },
            _retryCount,
            _retryDelay,
            null,
            ct);
    }

    public Task<bool> ExistsAsync(string remoteKey, CancellationToken ct)
    {
        return RetryHelper.ExecuteAsync(
            async token =>
            {
                var request = CreateRequest(Resolve(remoteKey), WebRequestMethods.Ftp.GetFileSize);
                try
                {
                    using var response = (FtpWebResponse)await request.GetResponseAsync().ConfigureAwait(false);
                    return true;
                }
                catch (WebException)
                {
                    return false;
                }
            },
            _retryCount,
            _retryDelay,
            null,
            ct);
    }

    public async Task<StorageTestResult> TestConnectionAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var names = await ListNamesAsync(_baseUri).ConfigureAwait(false);

            // Verify write access with a probe file.
            var probeKey = ".gbprobe-" + Guid.NewGuid().ToString("N");
            var upload = CreateRequest(Resolve(probeKey), WebRequestMethods.Ftp.UploadFile);
            var bytes = System.Text.Encoding.UTF8.GetBytes("probe");
            await using (var stream = await upload.GetRequestStreamAsync().ConfigureAwait(false))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            }
            using (await upload.GetResponseAsync().ConfigureAwait(false))
            {
                // Success.
            }
            var delete = CreateRequest(Resolve(probeKey), WebRequestMethods.Ftp.DeleteFile);
            using (await delete.GetResponseAsync().ConfigureAwait(false))
            {
                // Success.
            }

            sw.Stop();
            return new StorageTestResult
            {
                Success = true,
                Message = $"FTP is reachable and writable: {_baseUri} ({names.Count} entries)",
                LatencyMs = sw.ElapsedMilliseconds,
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new StorageTestResult
            {
                Success = false,
                Message = ex.Message,
                LatencyMs = sw.ElapsedMilliseconds,
            };
        }
    }

    private static void EnsureSuccess(FtpWebResponse response, string operation)
    {
        var code = (int)response.StatusCode;
        if (code >= 200 && code < 300)
        {
            return;
        }
        throw new IOException($"FTP {operation} failed: {code} {response.StatusDescription}".Trim());
    }

    public void Dispose()
    {
        // FtpWebRequest connections are not pooled with KeepAlive = false; nothing to release.
    }
}
