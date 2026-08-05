using System.Text;
using Chiola.Tds.Protocol.Framing;

namespace Chiola.Tds.Protocol.Tokens;

/// <summary>TDS_EED (0xE5) — Extended Error Data: mensajes de error/info del servidor con detalle estructurado.</summary>
internal sealed class EedToken
{
    public int MsgNumber { get; private init; }
    public byte State { get; private init; }
    public byte Severity { get; private init; }
    public string Message { get; private init; } = string.Empty;
    public string ServerName { get; private init; } = string.Empty;
    public string ProcedureName { get; private init; } = string.Empty;
    public int LineNumber { get; private init; }

    /// <summary>Convención Sybase: severity > 10 es error, &lt;= 10 es mensaje informativo.</summary>
    public bool IsError => Severity > 10;

    /// <summary>
    /// Layout reconstruido empíricamente contra ASE 16.1 real, con DOS muestras independientes: un
    /// mensaje informativo (cambio de charset durante el login, severity confirmado = 10 — justo el
    /// límite de "no es error") y un error real (tabla inexistente, severity confirmado = 16) — ver
    /// docs/protocol-notes.md. La segunda muestra corrigió un bug real de la primera pasada: severity
    /// NO es el segundo byte después de <c>state</c> (ahí siempre salía 0, clasificando errores reales
    /// como no-error) — es el ÚLTIMO byte de un bloque de 6 (<c>state(1)+reservado(4)+severity(1)</c>).
    /// El resto del layout (<c>sqlState</c>, <c>message</c>, <c>serverName</c>, <c>procedureName</c>,
    /// <c>lineNumber</c>, y la región <c>reserved2</c> de 8 bytes) se mantiene igual, ya verificado
    /// contra ambas muestras sin ajustes.
    /// </summary>
    public static async Task<EedToken> ReadAsync(TdsPacketReader reader, Encoding encoding, CancellationToken ct = default)
    {
        var msgNumber = await reader.ReadInt32BEAsync(ct).ConfigureAwait(false);
        var state = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        _ = await reader.ReadBytesAsync(4, ct).ConfigureAwait(false); // reservado/sin identificar
        var severity = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var sqlStateLength = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        _ = await reader.ReadBytesAsync(sqlStateLength, ct).ConfigureAwait(false); // sqlState — no expuesto todavía
        _ = await reader.ReadBytesAsync(8, ct).ConfigureAwait(false); // reservado/sin identificar
        var msgLength = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var message = await reader.ReadFixedStringAsync(msgLength, encoding, ct).ConfigureAwait(false);
        var serverLength = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var serverName = await reader.ReadFixedStringAsync(serverLength, encoding, ct).ConfigureAwait(false);
        var procLength = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var procName = await reader.ReadFixedStringAsync(procLength, encoding, ct).ConfigureAwait(false);
        var lineNumber = await reader.ReadInt32BEAsync(ct).ConfigureAwait(false);

        return new EedToken
        {
            MsgNumber = msgNumber,
            State = state,
            Severity = severity,
            Message = message,
            ServerName = serverName,
            ProcedureName = procName,
            LineNumber = lineNumber,
        };
    }
}
