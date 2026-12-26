namespace GreedyBackup.Core.Storage;

/// <summary>Read-only stream wrapper that reports progress and applies bandwidth throttling.</summary>
internal sealed class ProgressStream : Stream
{
    private readonly Stream _inner;
    private readonly long _total;
    private readonly IProgress<double>? _progress;
    private readonly ThrottleMeter? _throttle;
    private long _read;

    public ProgressStream(Stream inner, long total, IProgress<double>? progress, int throttleKbps)
    {
        _inner = inner;
        _total = total;
        _progress = progress;
        _throttle = throttleKbps > 0 ? new ThrottleMeter(throttleKbps) : null;
    }

    public override bool CanRead => true;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = _inner.Read(buffer, offset, count);
        Report(read);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Report(read);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private void Report(int read)
    {
        if (read <= 0)
        {
            return;
        }
        _read += read;
        if (_total > 0)
        {
            _progress?.Report((double)_read / _total);
        }
        _throttle?.DelayAsync(read, CancellationToken.None).GetAwaiter().GetResult();
    }

    public override void Flush() => _inner.Flush();
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }
        base.Dispose(disposing);
    }
}
