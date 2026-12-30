using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vestigium.Helpers.Network.Elevated;

internal static class ElevationProtocol
{
    public const int ProtocolVersion = 1;
    public const int MaxRequestFrameBytes = 64 * 1024;
    public const int MaxResponseFrameBytes = 16 * 1024 * 1024;
    public const int MaxConcurrentRequests = 4;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };
}

internal enum ElevationMessageKind
{
    Hello,
    HelloAck,
    Request,
    Progress,
    Response,
    Error,
    Cancel,
    Shutdown,
    ShutdownAck
}

internal sealed record ElevationMessage
{
    public ElevationMessageKind Kind { get; init; }
    public int? Version { get; init; }
    public string? Token { get; init; }
    public int? Pid { get; init; }
    public bool? Accepted { get; init; }
    public bool? CapabilitiesOnly { get; init; }
    public string? Id { get; init; }
    public string? Operation { get; init; }
    public string? PayloadType { get; init; }
    public JsonElement? Payload { get; init; }
    public string? Code { get; init; }
    public string? Message { get; init; }
}

internal static class ElevationFrame
{
    public static async Task WriteAsync(Stream stream, ElevationMessage message, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(message, ElevationProtocol.JsonOptions);
        if (jsonBytes.Length == 0 || jsonBytes.Length > maxBytes)
            throw new InvalidDataException($"Frame size {jsonBytes.Length} bytes exceeds maximum allowed {maxBytes} bytes.");

        var header = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)jsonBytes.Length);

        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(jsonBytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<ElevationMessage?> ReadAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var header = new byte[4];
        var read = await ReadExactAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (read == 0)
            return null;
        if (read < 4)
            throw new EndOfStreamException("Truncated frame length header.");

        var length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length == 0 || length > (uint)maxBytes)
            throw new InvalidDataException($"Frame size {length} bytes is outside the allowed range (1..{maxBytes}).");

        var payload = new byte[length];
        var payloadRead = await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        if (payloadRead < payload.Length)
            throw new EndOfStreamException("Truncated frame payload.");

        var message = JsonSerializer.Deserialize<ElevationMessage>(payload, ElevationProtocol.JsonOptions);
        if (message is null)
            throw new InvalidDataException("Empty or invalid JSON frame.");

        return message;
    }

    public static JsonElement SerializePayload<T>(T value)
        => JsonSerializer.SerializeToElement(value, ElevationProtocol.JsonOptions);

    public static T DeserializePayload<T>(JsonElement? payload)
    {
        if (payload is null)
            throw new InvalidDataException($"Missing payload for {typeof(T).Name}.");

        var result = payload.Value.Deserialize<T>(ElevationProtocol.JsonOptions);
        if (result is null)
            throw new InvalidDataException($"Could not deserialize payload as {typeof(T).Name}.");

        return result;
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (n == 0)
                return total;
            total += n;
        }

        return total;
    }
}
