using System.Buffers.Binary;
using GreedyBackup.Contracts;

namespace GreedyBackup.Tests;

public sealed class PipeProtocolTests
{
    private sealed class Sample
    {
        public string Name { get; set; } = string.Empty;
        public int Value { get; set; }
    }

    [Fact]
    public async Task WriteFrame_ReadFrame_roundtrip()
    {
        using var stream = new MemoryStream();
        await PipeProtocol.WriteFrameAsync(stream, new Sample { Name = "тест", Value = 42 });
        stream.Position = 0;

        var read = await PipeProtocol.ReadFrameAsync<Sample>(stream);

        Assert.NotNull(read);
        Assert.Equal("тест", read!.Name);
        Assert.Equal(42, read.Value);
    }

    [Fact]
    public async Task ReadFrame_returns_null_on_empty_stream()
    {
        using var stream = new MemoryStream();
        Assert.Null(await PipeProtocol.ReadFrameAsync<Sample>(stream));
    }

    [Fact]
    public async Task ReadFrame_rejects_invalid_length()
    {
        using var stream = new MemoryStream();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, -5);
        await stream.WriteAsync(header);
        stream.Position = 0;

        await Assert.ThrowsAsync<ServiceException>(() => PipeProtocol.ReadFrameAsync<Sample>(stream));
    }

    [Fact]
    public async Task WriteFrame_rejects_oversized_payload()
    {
        using var stream = new MemoryStream();
        var huge = new string('x', IpcConstants.MaxMessageBytes + 100);

        await Assert.ThrowsAsync<ServiceException>(() => PipeProtocol.WriteFrameAsync(stream, huge));
    }
}
