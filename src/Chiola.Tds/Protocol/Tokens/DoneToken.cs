using Chiola.Tds.Protocol.Framing;

namespace Chiola.Tds.Protocol.Tokens;

/// <summary>
/// TDS_DONE/TDS_DONEPROC/TDS_DONEINPROC (0xFD/0xFE/0xFF).
///
/// Layout reconstruido empíricamente contra ASE 16.1 real (dumps de bytes crudos de login y de
/// "SELECT 1"/"SELECT 1,'hello',3.5" — ver docs/protocol-notes.md): el cuerpo NO es un solo bloque
/// de 8 bytes como sugiere la documentación genérica de TDS — son **dos bloques encadenados de 6
/// bytes** (status+curcmd+rowcount, cada campo UInt16 **big-endian**, no 4 bytes de rowcount).
/// Confirmado con dos queries distintas que devuelven exactamente 1 fila cada una: el rowcount del
/// SEGUNDO bloque coincide exacto (=1) en ambas, mientras que el primero trae un curcmd distinto (16
/// para el SELECT, 0 para el segundo) — probablemente distingue "sentencia terminada" de "batch
/// terminado", pero no confirmado. Sin esto, sobran 4 bytes sin leer al final de la respuesta de
/// login que corrompen la siguiente lectura (bug real que apareció recién al reusar la conexión para
/// queries en la Fase A3 — el bug ya existía en A2, solo que sus tests no lo exponían porque cada uno
/// abre una conexión nueva).
/// </summary>
internal sealed class DoneToken
{
    private const ushort MoreResultsFlag = 0x0001;

    public ushort Status { get; private init; }
    public ushort CurrentCommand { get; private init; }
    public ushort RowCount { get; private init; }

    public bool MoreResults => (Status & MoreResultsFlag) != 0;

    public static async Task<DoneToken> ReadAsync(TdsPacketReader reader, CancellationToken ct = default)
    {
        _ = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false); // status, primer bloque
        _ = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false); // curcmd, primer bloque
        _ = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false); // rowcount, primer bloque

        var status = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false);
        var currentCommand = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false);
        var rowCount = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false);

        return new DoneToken
        {
            Status = status,
            CurrentCommand = currentCommand,
            RowCount = rowCount,
        };
    }
}
