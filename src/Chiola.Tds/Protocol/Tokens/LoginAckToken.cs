using System.Text;
using Chiola.Tds.Protocol.Framing;

namespace Chiola.Tds.Protocol.Tokens;

/// <summary>TDS_LOGINACK (0xAD) — confirmación del servidor al intento de login.</summary>
internal sealed class LoginAckToken
{
    public byte Ack { get; private init; }
    public byte[] TdsVersion { get; private init; } = Array.Empty<byte>();
    public string ServerName { get; private init; } = string.Empty;
    public byte[] ServerVersion { get; private init; } = Array.Empty<byte>();

    /// <summary>Para TDS 5.0: 5 = éxito, 6 = fallo. Se acepta también 1 (TDS 4.2) por compatibilidad.</summary>
    public bool Success => Ack is 1 or 5;

    public static async Task<LoginAckToken> ReadAsync(TdsPacketReader reader, Encoding encoding, CancellationToken ct = default)
    {
        // Mismo patrón "2 bytes sin identificar + length en big-endian" que ENVCHANGE — confirmado
        // empíricamente contra ASE 16.1 real (length=13 coincidió exacto con ack+version+name+serverVersion).
        _ = await reader.ReadBytesAsync(2, ct).ConfigureAwait(false); // reservado/sin identificar
        _ = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false); // length (BE)
        var ack = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var version = await reader.ReadBytesAsync(4, ct).ConfigureAwait(false);
        var nameLength = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var name = await reader.ReadFixedStringAsync(nameLength, encoding, ct).ConfigureAwait(false);
        var serverVersion = await reader.ReadBytesAsync(4, ct).ConfigureAwait(false);

        return new LoginAckToken
        {
            Ack = ack,
            TdsVersion = version,
            ServerName = name,
            ServerVersion = serverVersion,
        };
    }
}
