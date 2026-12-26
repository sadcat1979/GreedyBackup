using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GreedyBackup.Contracts;

/// <summary>JSON envelope for a request sent from the client to the service.</summary>
public sealed class IpcRequest
{
    public string Method { get; set; } = string.Empty;
    public JsonElement[]? Args { get; set; }
}

/// <summary>JSON envelope for a response sent from the service to the client.</summary>
public sealed class IpcResponse
{
    public bool Ok { get; set; }
    public JsonElement? Result { get; set; }
    public string? Error { get; set; }
    public string? ErrorType { get; set; }
}

public sealed class ServiceException : Exception
{
    public ServiceException(string message) : base(message) { }
    public ServiceException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Length-prefixed UTF-8 JSON frames: [int32 length][json payload].</summary>
public static class PipeProtocol
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task WriteFrameAsync(Stream stream, object payload, CancellationToken ct = default)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, payload.GetType(), Json);
        if (body.Length > IpcConstants.MaxMessageBytes)
        {
            throw new ServiceException($"Message of {body.Length} bytes exceeds the limit of {IpcConstants.MaxMessageBytes} bytes.");
        }

        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<T?> ReadFrameAsync<T>(Stream stream, CancellationToken ct = default)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
        {
            return default;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > IpcConstants.MaxMessageBytes)
        {
            throw new ServiceException($"Invalid frame length: {length}.");
        }

        var body = new byte[length];
        if (!await ReadExactAsync(stream, body, ct).ConfigureAwait(false))
        {
            throw new ServiceException("Unexpected end of stream while reading a frame.");
        }

        return JsonSerializer.Deserialize<T>(body, Json);
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return offset > 0 ? throw new ServiceException("Unexpected end of stream.") : false;
            }
            offset += read;
        }
        return true;
    }
}
