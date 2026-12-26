using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GreedyBackup.Tests;

/// <summary>
/// Minimal passive-mode FTP server on TcpListener for tests.
/// Supports USER/PASS, TYPE, PASV, SIZE, NLST, STOR, RETR, DELE, RNFR/RNTO, MKD, CWD, QUIT.
/// </summary>
internal sealed class FakeFtpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private Task? _loop;

    public int Port { get; }
    public string BaseUrl => $"ftp://127.0.0.1:{Port}/";
    public string? LastUser { get; private set; }
    public string? LastPassword { get; private set; }
    public ConcurrentQueue<string> Commands { get; } = new();

    public FakeFtpServer()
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
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private static string Normalize(string path)
    {
        var value = path.Trim();
        if (!value.StartsWith('/'))
        {
            value = "/" + value;
        }
        return value.Replace('\\', '/');
    }

    /// <summary>Resolves an FTP argument against the current directory (empty = current directory).</summary>
    private static string ResolvePath(string cwd, string argument)
    {
        var value = argument.Trim();
        if (value.Length == 0)
        {
            return cwd.EndsWith('/') ? cwd : cwd + "/";
        }
        if (value.StartsWith('/'))
        {
            return Normalize(value);
        }
        var combined = cwd.EndsWith('/') ? cwd + value : cwd + "/" + value;
        return Normalize(combined);
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

                await writer.WriteLineAsync("220 Fake FTP ready");

                TcpListener? dataListener = null;
                string? renameFrom = null;
                string cwd = "/";

                while (!_cts.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync();
                    if (line is null)
                    {
                        break;
                    }
                    var space = line.IndexOf(' ');
                    var command = (space < 0 ? line : line[..space]).ToUpperInvariant();
                    var argument = space < 0 ? string.Empty : line[(space + 1)..];
                    Commands.Enqueue(line);

                    switch (command)
                    {
                        case "USER":
                            LastUser = argument;
                            await writer.WriteLineAsync("331 Password required");
                            break;
                        case "PASS":
                            LastPassword = argument;
                            await writer.WriteLineAsync("230 Logged in");
                            break;
                        case "TYPE":
                        case "OPTS":
                        case "NOOP":
                            await writer.WriteLineAsync("200 OK");
                            break;
                        case "FEAT":
                            await writer.WriteLineAsync("211-Features:");
                            await writer.WriteLineAsync("211 End");
                            break;
                        case "PWD":
                        case "XPWD":
                            await writer.WriteLineAsync($"257 \"{cwd}\" is current directory");
                            break;
                        case "CWD":
                            cwd = Normalize(argument);
                            await writer.WriteLineAsync("250 Directory changed");
                            break;
                        case "MKD":
                            await writer.WriteLineAsync("257 Directory created");
                            break;
                        case "PASV":
                        {
                            dataListener?.Stop();
                            dataListener = new TcpListener(IPAddress.Loopback, 0);
                            dataListener.Start();
                            var port = ((IPEndPoint)dataListener.LocalEndpoint).Port;
                            await writer.WriteLineAsync($"227 Entering Passive Mode (127,0,0,1,{port / 256},{port % 256})");
                            break;
                        }
                        case "SIZE":
                        {
                            var path = ResolvePath(cwd, argument);
                            if (_files.TryGetValue(path, out var data))
                            {
                                await writer.WriteLineAsync($"213 {data.Length}");
                            }
                            else
                            {
                                await writer.WriteLineAsync("550 File not found");
                            }
                            break;
                        }
                        case "NLST":
                        {
                            var path = ResolvePath(cwd, argument);
                            var folder = path.EndsWith('/') ? path : path + "/";
                            await writer.WriteLineAsync("150 Opening data connection");
                            using (var dataClient = await AcceptDataAsync(dataListener))
                            {
                                var names = _files.Keys
                                    .Where(k => k.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                                    .Select(k => k[folder.Length..])
                                    .Where(n => n.Length > 0 && !n.Contains('/'))
                                    .ToList();
                                var payload = Encoding.ASCII.GetBytes(string.Join("\r\n", names) + (names.Count > 0 ? "\r\n" : string.Empty));
                                await dataClient.GetStream().WriteAsync(payload);
                                dataClient.GetStream().Flush();
                            }
                            dataListener?.Stop();
                            dataListener = null;
                            await writer.WriteLineAsync("226 Transfer complete");
                            break;
                        }
                        case "STOR":
                        {
                            var path = ResolvePath(cwd, argument);
                            await writer.WriteLineAsync("150 Opening data connection");
                            using (var dataClient = await AcceptDataAsync(dataListener))
                            using (var ms = new MemoryStream())
                            {
                                await dataClient.GetStream().CopyToAsync(ms);
                                _files[path] = ms.ToArray();
                            }
                            dataListener?.Stop();
                            dataListener = null;
                            await writer.WriteLineAsync("226 Transfer complete");
                            break;
                        }
                        case "RETR":
                        {
                            var path = ResolvePath(cwd, argument);
                            if (!_files.TryGetValue(path, out var content))
                            {
                                await writer.WriteLineAsync("550 File not found");
                                break;
                            }
                            await writer.WriteLineAsync("150 Opening data connection");
                            using (var dataClient = await AcceptDataAsync(dataListener))
                            {
                                await dataClient.GetStream().WriteAsync(content);
                                dataClient.GetStream().Flush();
                            }
                            dataListener?.Stop();
                            dataListener = null;
                            await writer.WriteLineAsync("226 Transfer complete");
                            break;
                        }
                        case "DELE":
                        {
                            var path = ResolvePath(cwd, argument);
                            await writer.WriteLineAsync(_files.TryRemove(path, out _) ? "250 Deleted" : "550 File not found");
                            break;
                        }
                        case "RNFR":
                            renameFrom = ResolvePath(cwd, argument);
                            await writer.WriteLineAsync(_files.ContainsKey(renameFrom) ? "350 Ready for RNTO" : "550 File not found");
                            break;
                        case "RNTO":
                        {
                            var target = ResolvePath(cwd, argument);
                            if (renameFrom is not null && _files.TryRemove(renameFrom, out var content))
                            {
                                _files[target] = content;
                                await writer.WriteLineAsync("250 Renamed");
                            }
                            else
                            {
                                await writer.WriteLineAsync("550 Rename failed");
                            }
                            renameFrom = null;
                            break;
                        }
                        case "QUIT":
                            await writer.WriteLineAsync("221 Bye");
                            return;
                        default:
                            await writer.WriteLineAsync("502 Command not implemented");
                            break;
                    }
                }
            }
            catch
            {
                // Ignore client errors.
            }
        }
    }

    private static async Task<TcpClient> AcceptDataAsync(TcpListener? listener)
    {
        if (listener is null)
        {
            throw new InvalidOperationException("No PASV listener active.");
        }
        return await listener.AcceptTcpClientAsync();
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
