using System.Diagnostics;

namespace GreedyBackup.Core.Storage;

/// <summary>
/// Storage provider for a file-system destination: a local folder or an SMB share (UNC path).
/// Uploads go to a temporary ".gbtmp" name and are renamed on completion.
/// </summary>
public class FileSystemStorageProvider : IStorageProvider
{
    private readonly string _root;
    private readonly int _retryCount;
    private readonly TimeSpan _retryDelay;
    private readonly int _throttleKbps;
    private SmbConnection? _connection;

    public FileSystemStorageProvider(
        string root,
        int retryCount = 3,
        TimeSpan? retryDelay = null,
        int throttleKbps = 0,
        SmbConnection? connection = null)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new ArgumentException("Storage root is empty.", nameof(root));
        }
        _root = Path.GetFullPath(root);
        _retryCount = Math.Max(1, retryCount);
        _retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(200);
        _throttleKbps = Math.Max(0, throttleKbps);
        _connection = connection;
    }

    public string Root => _root;

    public Task UploadAsync(string localPath, string remoteKey, IProgress<double>? progress, CancellationToken ct)
    {
        return RetryHelper.ExecuteAsync(
            async token =>
            {
                var destination = Resolve(remoteKey);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

                var temp = destination + ".gbtmp";
                await CopyFileAsync(localPath, temp, progress, token).ConfigureAwait(false);
                File.Move(temp, destination, overwrite: true);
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
                var source = Resolve(remoteKey);
                Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
                await CopyFileAsync(source, localPath, progress, token).ConfigureAwait(false);
            },
            _retryCount,
            _retryDelay,
            null,
            ct);
    }

    public Task<IReadOnlyList<StorageItem>> ListAsync(string prefix, CancellationToken ct)
    {
        return RetryHelper.ExecuteAsync<IReadOnlyList<StorageItem>>(
            token =>
            {
                token.ThrowIfCancellationRequested();
                var result = new List<StorageItem>();
                var directory = Resolve(prefix);
                if (!Directory.Exists(directory))
                {
                    return Task.FromResult<IReadOnlyList<StorageItem>>(result);
                }

                foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                {
                    token.ThrowIfCancellationRequested();
                    var info = new FileInfo(file);
                    var key = Path.GetRelativePath(_root, file).Replace('\\', '/');
                    result.Add(new StorageItem
                    {
                        Key = key,
                        Size = info.Length,
                        LastModifiedUtc = info.LastWriteTimeUtc,
                    });
                }
                return Task.FromResult<IReadOnlyList<StorageItem>>(result);
            },
            _retryCount,
            _retryDelay,
            null,
            ct);
    }

    public Task DeleteAsync(string remoteKey, CancellationToken ct)
    {
        return RetryHelper.ExecuteAsync(
            token =>
            {
                token.ThrowIfCancellationRequested();
                var path = Resolve(remoteKey);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                return Task.CompletedTask;
            },
            _retryCount,
            _retryDelay,
            null,
            ct);
    }

    public Task<bool> ExistsAsync(string remoteKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(File.Exists(Resolve(remoteKey)));
    }

    public Task<StorageTestResult> TestConnectionAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (!Directory.Exists(_root))
            {
                Directory.CreateDirectory(_root);
            }

            var probe = Path.Combine(_root, ".gbprobe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
            sw.Stop();

            return Task.FromResult(new StorageTestResult
            {
                Success = true,
                Message = $"Folder is writable: {_root}",
                LatencyMs = sw.ElapsedMilliseconds,
            });
        }
        catch (Exception ex)
        {
            sw.Stop();
            return Task.FromResult(new StorageTestResult
            {
                Success = false,
                Message = ex.Message,
                LatencyMs = sw.ElapsedMilliseconds,
            });
        }
    }

    protected string Resolve(string key)
    {
        var normalized = key.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(_root, normalized));
        if (!full.StartsWith(_root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Key '{key}' escapes the storage root.");
        }
        return full;
    }

    private async Task CopyFileAsync(string source, string destination, IProgress<double>? progress, CancellationToken ct)
    {
        var total = new FileInfo(source).Length;
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous);

        var buffer = new byte[1 << 16];
        long copied = 0;
        var throttle = _throttleKbps > 0 ? new ThrottleMeter(_throttleKbps) : null;

        while (true)
        {
            var read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            copied += read;
            if (total > 0)
            {
                progress?.Report((double)copied / total);
            }
            if (throttle is not null)
            {
                await throttle.DelayAsync(read, ct).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        _connection?.Dispose();
        _connection = null;
        GC.SuppressFinalize(this);
    }
}

/// <summary>Simple bandwidth limiter for uploads/downloads.</summary>
internal sealed class ThrottleMeter
{
    private readonly long _bytesPerSecond;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _sent;

    public ThrottleMeter(int kbps)
    {
        _bytesPerSecond = (long)kbps * 1024;
    }

    public async Task DelayAsync(int bytes, CancellationToken ct)
    {
        if (_bytesPerSecond <= 0)
        {
            return;
        }
        _sent += bytes;
        var expectedMs = _sent * 1000.0 / _bytesPerSecond;
        var actualMs = _clock.Elapsed.TotalMilliseconds;
        var wait = expectedMs - actualMs;
        if (wait > 1)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(wait, 5000)), ct).ConfigureAwait(false);
        }
    }
}
