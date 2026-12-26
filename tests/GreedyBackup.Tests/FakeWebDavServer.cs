using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GreedyBackup.Tests;

/// <summary>
/// Minimal HTTP/1.1 WebDAV server on TcpListener for tests: PUT, MOVE, DELETE, GET, HEAD, PROPFIND.
/// Files live in memory under a virtual root ("/dav/").
/// </summary>
internal sealed class FakeWebDavServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _root = "/dav/";
    private Task? _loop;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}/dav/";
    public string? LastAuthorization { get; private set; }

    public FakeWebDavServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptLoopAsync);
    }

    public IReadOnlyDictionary<string, byte[]> Files => _files;

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var request = await ReadRequestAsync(stream);
                if (request is null)
                {
                    return;
                }

                if (request.Headers.TryGetValue("Authorization", out var auth))
                {
                    LastAuthorization = auth;
                }

                var (status, body, contentType, extraHeaders) = Dispatch(request);
                await WriteResponseAsync(stream, status, body, contentType, extraHeaders);
            }
            catch
            {
                // Ignore malformed requests in the fake server.
            }
        }
    }

    private sealed class Request
    {
        public string Method { get; init; } = string.Empty;
        public string Path { get; init; } = string.Empty;
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public byte[] Body { get; set; } = Array.Empty<byte>();
    }

    private static async Task<Request?> ReadRequestAsync(NetworkStream stream)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one);
            if (read == 0)
            {
                return null;
            }
            buffer.Add(one[0]);
            var count = buffer.Count;
            if (count >= 4 && buffer[count - 4] == '\r' && buffer[count - 3] == '\n' && buffer[count - 2] == '\r' && buffer[count - 1] == '\n')
            {
                break;
            }
        }

        var headerText = Encoding.ASCII.GetString(buffer.ToArray());
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return null;
        }
        var parts = lines[0].Split(' ');
        if (parts.Length < 2)
        {
            return null;
        }

        var request = new Request
        {
            Method = parts[0].ToUpperInvariant(),
            Path = parts[1],
        };
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0)
            {
                request.Headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
            }
        }

        if (request.Headers.TryGetValue("Content-Length", out var lengthText) && int.TryParse(lengthText, out var length) && length > 0)
        {
            var body = new byte[length];
            var offset = 0;
            while (offset < length)
            {
                var read = await stream.ReadAsync(body.AsMemory(offset, length - offset));
                if (read == 0)
                {
                    break;
                }
                offset += read;
            }
            request.Body = body;
        }
        else if (request.Headers.TryGetValue("Transfer-Encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            request.Body = await ReadChunkedAsync(stream);
        }

        return request;
    }

    private static async Task<byte[]> ReadChunkedAsync(NetworkStream stream)
    {
        var result = new MemoryStream();
        while (true)
        {
            var line = await ReadLineAsync(stream);
            var size = Convert.ToInt32(line.Split(';')[0].Trim(), 16);
            if (size == 0)
            {
                await ReadLineAsync(stream); // trailing CRLF
                break;
            }
            var chunk = new byte[size];
            var offset = 0;
            while (offset < size)
            {
                var read = await stream.ReadAsync(chunk.AsMemory(offset, size - offset));
                if (read == 0) break;
                offset += read;
            }
            result.Write(chunk);
            await ReadLineAsync(stream); // CRLF after chunk
        }
        return result.ToArray();
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one);
            if (read == 0) break;
            if (one[0] == '\n') break;
            if (one[0] != '\r') bytes.Add(one[0]);
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private (int Status, byte[] Body, string ContentType, List<(string Name, string Value)> Headers) Dispatch(Request request)
    {
        var path = Uri.UnescapeDataString(request.Path);
        var headers = new List<(string, string)>();

        if (!path.StartsWith(_root, StringComparison.OrdinalIgnoreCase))
        {
            return (404, Array.Empty<byte>(), "text/plain", headers);
        }

        switch (request.Method)
        {
            case "PUT":
                _files[path] = request.Body;
                return (201, Array.Empty<byte>(), "text/plain", headers);

            case "MKCOL":
                // Folders are implicit in this fake server.
                return (201, Array.Empty<byte>(), "text/plain", headers);

            case "MOVE":
            {
                var destination = request.Headers["Destination"];
                var destPath = Uri.UnescapeDataString(new Uri(destination).AbsolutePath);
                if (!_files.TryRemove(path, out var content))
                {
                    return (404, Array.Empty<byte>(), "text/plain", headers);
                }
                _files[destPath] = content;
                return (204, Array.Empty<byte>(), "text/plain", headers);
            }

            case "DELETE":
                return _files.TryRemove(path, out _)
                    ? (204, Array.Empty<byte>(), "text/plain", headers)
                    : (404, Array.Empty<byte>(), "text/plain", headers);

            case "GET":
                return _files.TryGetValue(path, out var data)
                    ? (200, data, "application/octet-stream", headers)
                    : (404, Array.Empty<byte>(), "text/plain", headers);

            case "HEAD":
            {
                if (_files.TryGetValue(path, out var headData))
                {
                    headers.Add(("Content-Length", headData.Length.ToString()));
                    return (200, Array.Empty<byte>(), "application/octet-stream", headers);
                }
                return (404, Array.Empty<byte>(), "text/plain", headers);
            }

            case "PROPFIND":
                return (207, BuildPropFind(path), "application/xml; charset=utf-8", headers);

            default:
                return (405, Array.Empty<byte>(), "text/plain", headers);
        }
    }

    private byte[] BuildPropFind(string folderPath)
    {
        var folder = folderPath.EndsWith('/') ? folderPath : folderPath + "/";
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><D:multistatus xmlns:D=\"DAV:\">");

        // The requested collection itself.
        sb.Append($"<D:response><D:href>{folder}</D:href><D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");

        var children = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // path -> isCollection
        foreach (var key in _files.Keys)
        {
            if (!key.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var remainder = key[folder.Length..];
            if (remainder.Length == 0)
            {
                continue;
            }
            var slash = remainder.IndexOf('/');
            if (slash < 0)
            {
                children[folder + remainder] = false;
            }
            else
            {
                children[folder + remainder[..(slash + 1)]] = true;
            }
        }

        foreach (var (child, isCollection) in children)
        {
            if (isCollection)
            {
                sb.Append($"<D:response><D:href>{child}</D:href><D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
            }
            else
            {
                var size = _files[child].Length;
                sb.Append($"<D:response><D:href>{child}</D:href><D:propstat><D:prop><D:resourcetype/><D:getcontentlength>{size}</D:getcontentlength><D:getlastmodified>Mon, 01 Jan 2026 00:00:00 GMT</D:getlastmodified></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
            }
        }

        sb.Append("</D:multistatus>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int status, byte[] body, string contentType, List<(string Name, string Value)> headers)
    {
        var reason = status switch
        {
            200 => "OK",
            201 => "Created",
            204 => "No Content",
            207 => "Multi-Status",
            404 => "Not Found",
            405 => "Method Not Allowed",
            _ => "Status",
        };

        var hasContentLength = headers.Any(h => h.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase));
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {status} {reason}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        if (!hasContentLength)
        {
            sb.Append($"Content-Length: {body.Length}\r\n");
        }
        foreach (var (name, value) in headers)
        {
            sb.Append($"{name}: {value}\r\n");
        }
        sb.Append("Connection: close\r\n\r\n");

        var head = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(head);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body);
        }
        await stream.FlushAsync();
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Ignore shutdown errors.
        }
        _cts.Dispose();
    }
}
