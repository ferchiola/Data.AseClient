using Chiola.Tds.Protocol.Framing;
using Chiola.Tds.Protocol.Logging;

namespace Chiola.Tds.Protocol.Tokens;

/// <summary>
/// Implementa el contrato "nunca crashear ante un token desconocido, loguear y continuar si es
/// seguro hacerlo". Asume el patrón reservado(2)+length(2,BE) que siguen la mayoría de los tokens
/// variables observados contra ASE real (ENVCHANGE, LOGINACK, ROWFMT, CONTROL) y salta esa cantidad
/// de bytes — es "seguro" precisamente porque ese patrón es autodescriptivo (trae su propia
/// longitud). Los tokens de tamaño fijo sin ese patrón (ej. DONE) tienen su propio handler dedicado y
/// nunca deberían llegar acá; si uno nuevo apareciera sin handler, no hay forma segura de adivinar
/// cuántos bytes saltar — se deja que falle explícito en vez de desincronizar el stream en silencio.
/// </summary>
internal static class CatchAllToken
{
    public static async Task SkipAsync(TdsPacketReader reader, byte tokenByte, ITdsLogger? logger, CancellationToken ct = default)
    {
        _ = await reader.ReadBytesAsync(2, ct).ConfigureAwait(false); // reservado/sin identificar
        var length = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false);
        if (length > 0)
            _ = await reader.ReadBytesAsync(length, ct).ConfigureAwait(false);

        logger?.Warn($"Token TDS desconocido (0x{tokenByte:X2}) saltado — {length} bytes de contenido descartados.");
    }
}
