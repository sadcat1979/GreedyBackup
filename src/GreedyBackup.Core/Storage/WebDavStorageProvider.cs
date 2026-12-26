using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace GreedyBackup.Core.Storage;

/// <summary>
/// WebDAV storage provider: PUT to a temporary name, MOVE on completion,
/// PROPFIND for listing, GET/DELETE/HEAD for the rest.
/// Supports Basic/NTLM credentials, custom CA thumbprints and self-signed certificates.
/// </summary>
public sealed class WebDavStorageProvider : IStorageProvider
{
    private static readonly XNamespace Dav = "DAV:";

    private readonly HttpClient _client;
    private readonly Uri _baseUri;
    private readonly int _retryCount;
    private readonly TimeSpan _retryDelay;
    private readonly int _throttleKbps;

    public WebDavStorageProvider(
        string baseUrl,
        string? username = null,
        string? password = null,
        bool allowSelfSignedCertificate = false,
        string? certificateThumbprint = null,
        int timeoutSeconds = 60,
        int retryCount = 3,
        TimeSpan? retryDelay = null,
        int throttleKbps = 0)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException($"WebDAV URL is invalid: {baseUrl}", nameof(baseUrl));
        }

        _baseUri = uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
        _retryCount = Math.Max(1, retryCount);
        _retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(200);
        _throttleKbps = Math.Max(0, throttleKbps);

        var handler = new HttpClientHandler
        {
            PreAuthenticate = true,
            AllowAutoRedirect = true,
        };
        if (!string.IsNullOrWhiteSpace(username))
        {
            handler.Credentials = new NetworkCredential(username, password ?? string.Empty);
        }
        if (allowSelfSignedCertificate || !string.IsNullOrWhiteSpace(certificateThumbprint))
        {
            handler.ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
                allowSelfSignedCertificate || MatchesThumbprint(cert, certificateThumbprint);
        }

        _client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(5, timeoutSeconds)),
        };

        if (!string.IsNullOrWhiteSpace(username))
        {
            // Send Basic credentials pre-emptively: many WebDAV servers do not issue a 401 challenge.
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
    }

    private static bool MatchesThumbprint(System.Security.Cryptography.X509Certificates.X509Certificate2? cert, string? thumbprint)
    {
        if (cert is null || string.IsNullOrWhiteSpace(thumbprint))
        {
            return false;
        }
        var normalized = thumbprint.Replace(" ", string.Empty).Replace(":", string.Empty);
        return string.Equals(cert.Thumbprint, normalized, StringComparison.OrdinalIgnoreCase);
    }

    private Uri Resolve(string key)
    {
        var segments = key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var escaped = string.Join("/", segments.Select(Uri.EscapeDataString));
        return new Uri(_baseUri, escaped);
    }

    /// <summary>Returns the path of an absolute URI relative to the WebDAV base URI (no leading/trailing slash).</summary>
    private string RelativeKey(Uri absolute)
    {
        var basePath = _baseUri.AbsolutePath;
        var path = absolute.AbsolutePath;
        var index = path.IndexOf(basePath, StringComparison.OrdinalIgnoreCase);
        var key = index >= 0 ? path[(index + basePath.Length)..] : path;
        return key.Trim('/');
    }

    public Task UploadAsync(string localPath, string remoteKey, IProgress<double>? progress, CancellationToken ct)
    {
        return RetryHelper.ExecuteAsync(
            async token =>
            {
                var destination = Resolve(remoteKey);
                var temp = new Uri(destination.AbsoluteUri + ".gbtmp");
                await EnsureCollectionsAsync(remoteKey, token).ConfigureAwait(false);

                var length = new FileInfo(localPath).Length;
                await using (var file = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous))
                {
                    var stream = new ProgressStream(file, length, progress, _throttleKbps);
                    using var content = new StreamContent(stream);
                    content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    using var put = new HttpRequestMessage(HttpMethod.Put, temp) { Content = content };
                    using var putResponse = await _client.SendAsync(put, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    await EnsureSuccessAsync(putResponse, "PUT", token).ConfigureAwait(false);
                }

                using var move = new HttpRequestMessage(new HttpMethod("MOVE"), temp);
                move.Headers.TryAddWithoutValidation("Destination", destination.AbsoluteUri);
                move.Headers.TryAddWithoutValidation("Overwrite", "T");
                using var moveResponse = await _client.SendAsync(move, token).ConfigureAwait(false);

                if (moveResponse.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
                {
                    // Server without MOVE support: upload directly to the final name.
                    await using var retryFile = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous);
                    using var retryContent = new StreamContent(retryFile);
                    using var direct = new HttpRequestMessage(HttpMethod.Put, destination) { Content = retryContent };
                    using var directResponse = await _client.SendAsync(direct, token).ConfigureAwait(false);
                    await EnsureSuccessAsync(directResponse, "PUT", token).ConfigureAwait(false);
                    return;
                }

                await EnsureSuccessAsync(moveResponse, "MOVE", token).ConfigureAwait(false);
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
                using var response = await _client.GetAsync(Resolve(remoteKey), HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                await EnsureSuccessAsync(response, "GET", token).ConfigureAwait(false);

                var total = response.Content.Headers.ContentLength ?? 0;
                await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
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
                    if (total > 0)
                    {
                        progress?.Report((double)copied / total);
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

    public Task<IReadOnlyList<StorageItem>> ListAsync(string prefix, CancellationToken ct)
    {
        return RetryHelper.ExecuteAsync<IReadOnlyList<StorageItem>>(
            async token =>
            {
                var items = new List<StorageItem>();
                var root = Resolve(prefix);
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                await PropFindAsync(root, items, visited, token).ConfigureAwait(false);
                return (IReadOnlyList<StorageItem>)items;
            },
            _retryCount,
            _retryDelay,
            null,
            ct);
    }

    /// <summary>
    /// Creates missing parent collections with MKCOL. Many WebDAV servers reject a PUT
    /// into a folder that does not exist yet.
    /// </summary>
    private async Task EnsureCollectionsAsync(string key, CancellationToken ct)
    {
        var segments = key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length <= 1)
        {
            return;
        }

        var current = string.Empty;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            current = current.Length == 0 ? segments[i] : current + "/" + segments[i];
            using var request = new HttpRequestMessage(new HttpMethod("MKCOL"), Resolve(current));
            using var response = await _client.SendAsync(request, ct).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            // 201 created, 200 OK, 405 already exists, 301 moved (trailing slash redirect).
            if (code is not (200 or 201 or 301 or 405))
            {
                throw new IOException($"WebDAV MKCOL '{current}' failed: {code} {response.ReasonPhrase}");
            }
        }
    }

    private async Task PropFindAsync(Uri folder, List<StorageItem> items, HashSet<string> visited, CancellationToken ct)
    {
        var folderKey = RelativeKey(folder);
        if (!visited.Add(folderKey))
        {
            return;
        }

        using var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), folder);
        request.Headers.TryAddWithoutValidation("Depth", "1");
        request.Content = new StringContent(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><D:propfind xmlns:D=\"DAV:\"><D:prop><D:resourcetype/><D:getcontentlength/><D:getlastmodified/></D:prop></D:propfind>",
            Encoding.UTF8,
            "application/xml");
        using var response = await _client.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, "PROPFIND", ct).ConfigureAwait(false);

        var xml = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var document = XDocument.Parse(xml);
        var basePath = _baseUri.AbsolutePath;

        foreach (var entry in document.Descendants(Dav + "response"))
        {
            var href = entry.Element(Dav + "href")?.Value;
            if (string.IsNullOrEmpty(href))
            {
                continue;
            }

            var isCollection = entry.Descendants(Dav + "collection").Any();
            var decoded = Uri.UnescapeDataString(href);
            var path = decoded.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? new Uri(decoded).AbsolutePath
                : decoded;

            var index = path.IndexOf(basePath, StringComparison.OrdinalIgnoreCase);
            var key = index >= 0 ? path[(index + basePath.Length)..] : path;
            key = key.Trim('/');

            if (string.IsNullOrEmpty(key) || string.Equals(key, folderKey, StringComparison.OrdinalIgnoreCase))
            {
                continue; // the requested folder itself
            }

            if (isCollection)
            {
                await PropFindAsync(new Uri(_baseUri, key + "/"), items, visited, ct).ConfigureAwait(false);
                continue;
            }

            long size = 0;
            var sizeText = entry.Descendants(Dav + "getcontentlength").FirstOrDefault()?.Value;
            if (sizeText is not null)
            {
                long.TryParse(sizeText, out size);
            }

            DateTimeOffset? modified = null;
            var modifiedText = entry.Descendants(Dav + "getlastmodified").FirstOrDefault()?.Value;
            if (modifiedText is not null && DateTimeOffset.TryParse(modifiedText, out var parsed))
            {
                modified = parsed.ToUniversalTime();
            }

            items.Add(new StorageItem
            {
                Key = key,
                Size = size,
                LastModifiedUtc = modified,
            });
        }
    }

    public Task DeleteAsync(string remoteKey, CancellationToken ct)
    {
        return RetryHelper.ExecuteAsync(
            async token =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Delete, Resolve(remoteKey));
                using var response = await _client.SendAsync(request, token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return;
                }
                await EnsureSuccessAsync(response, "DELETE", token).ConfigureAwait(false);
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
                using var request = new HttpRequestMessage(HttpMethod.Head, Resolve(remoteKey));
                using var response = await _client.SendAsync(request, token).ConfigureAwait(false);
                return response.IsSuccessStatusCode;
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
            using var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), _baseUri);
            request.Headers.TryAddWithoutValidation("Depth", "0");
            using var response = await _client.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                sw.Stop();
                return new StorageTestResult
                {
                    Success = false,
                    Message = $"WebDAV returned {(int)response.StatusCode} {response.ReasonPhrase}.",
                    LatencyMs = sw.ElapsedMilliseconds,
                };
            }

            // Verify write access with a probe file.
            var probe = new Uri(_baseUri, ".gbprobe-" + Guid.NewGuid().ToString("N"));
            using (var content = new ByteArrayContent(Encoding.UTF8.GetBytes("probe")))
            using (var put = new HttpRequestMessage(HttpMethod.Put, probe) { Content = content })
            using (var putResponse = await _client.SendAsync(put, ct).ConfigureAwait(false))
            {
                if (!putResponse.IsSuccessStatusCode)
                {
                    sw.Stop();
                    return new StorageTestResult
                    {
                        Success = false,
                        Message = $"WebDAV is not writable: {(int)putResponse.StatusCode} {putResponse.ReasonPhrase}.",
                        LatencyMs = sw.ElapsedMilliseconds,
                    };
                }
            }
            using (var delete = new HttpRequestMessage(HttpMethod.Delete, probe))
            using (await _client.SendAsync(delete, ct).ConfigureAwait(false))
            {
                // Ignore probe deletion errors.
            }

            sw.Stop();
            return new StorageTestResult
            {
                Success = true,
                Message = $"WebDAV is reachable and writable: {_baseUri}",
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

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string operation, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        var body = string.Empty;
        try
        {
            body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Ignore body read failures.
        }
        throw new IOException($"WebDAV {operation} failed: {(int)response.StatusCode} {response.ReasonPhrase} {body}".Trim());
    }

    public void Dispose() => _client.Dispose();
}
