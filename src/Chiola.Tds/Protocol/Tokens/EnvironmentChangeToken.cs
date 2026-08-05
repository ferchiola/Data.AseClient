using System.Text;
using Chiola.Tds.Protocol.Framing;

namespace Chiola.Tds.Protocol.Tokens;

internal static class EnvironmentChangeType
{
    public const byte Database = 0x01;
    public const byte Language = 0x02;
    public const byte Charset = 0x03;
    public const byte PacketSize = 0x04;
}

/// <summary>TDS_ENVCHANGE (0xE3) — el servidor informa un cambio de contexto (database, charset, etc.).</summary>
internal sealed class EnvironmentChangeToken
{
    public byte EnvironmentType { get; private init; }
    public string OldValue { get; private init; } = string.Empty;
    public string NewValue { get; private init; } = string.Empty;

    public static async Task<EnvironmentChangeToken> ReadAsync(TdsPacketReader reader, Encoding encoding, CancellationToken ct = default)
    {
        // Layout confirmado empíricamente contra ASE 16.1 real (dump de bytes crudos, ver
        // docs/protocol-notes.md): 2 bytes sin identificar (siempre presentes, se descartan) seguidos
        // de la longitud real en BIG-ENDIAN (a diferencia del resto del payload, que es little-endian)
        // — length cubre exactamente envType+old_len+old_value+new_len+new_value, verificado byte a
        // byte contra dos ocurrencias reales (charset y packet size).
        _ = await reader.ReadBytesAsync(2, ct).ConfigureAwait(false); // reservado/sin identificar
        _ = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false); // length (BE)
        var envType = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var oldLength = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var oldValue = await reader.ReadFixedStringAsync(oldLength, encoding, ct).ConfigureAwait(false);
        var newLength = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var newValue = await reader.ReadFixedStringAsync(newLength, encoding, ct).ConfigureAwait(false);

        return new EnvironmentChangeToken
        {
            EnvironmentType = envType,
            OldValue = oldValue,
            NewValue = newValue,
        };
    }
}
