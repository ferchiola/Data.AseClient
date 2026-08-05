using Chiola.Tds.Protocol.Framing;

namespace Chiola.Tds.Protocol.Tokens;

/// <summary>
/// TDS_RETURNSTATUS (0x79) — el valor de <c>RETURN</c> de un stored procedure ejecutado vía
/// <c>EXEC @var = proc</c>. A diferencia de ENVCHANGE/LOGINACK/ROWFMT/CONTROL, es de tamaño FIJO (4
/// bytes, sin prefijo de reservado+longitud) — confirmado empíricamente: tratarlo con el patrón
/// genérico de <see cref="CatchAllToken"/> desincroniza el resto del stream (bug real encontrado en
/// la Fase B, ver docs/protocol-notes.md).
/// </summary>
internal static class ReturnStatusToken
{
    public static async Task<int> ReadAsync(TdsPacketReader reader, CancellationToken ct = default) =>
        await reader.ReadInt32BEAsync(ct).ConfigureAwait(false);
}
