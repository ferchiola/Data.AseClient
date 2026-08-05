using Chiola.Tds.Protocol.Framing;

namespace Chiola.Tds.Protocol.Tokens;

/// <summary>
/// TDS_CONTROL (0xAE) — aparece entre ROWFMT y ROW en las respuestas de query reales contra ASE
/// 16.1; contenido no interpretado todavía (visto siempre en cero, 1 byte por columna — probable
/// bitmap de flags por columna, sin confirmar). Mismo patrón reservado(2)+length(2,BE) que
/// ENVCHANGE/LOGINACK/ROWFMT.
/// </summary>
internal static class ControlToken
{
    public static async Task SkipAsync(TdsPacketReader reader, CancellationToken ct = default)
    {
        _ = await reader.ReadBytesAsync(2, ct).ConfigureAwait(false); // reservado/sin identificar
        var length = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false);
        if (length > 0)
            _ = await reader.ReadBytesAsync(length, ct).ConfigureAwait(false);
    }
}
