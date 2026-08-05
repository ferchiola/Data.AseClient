using System.Text;
using Chiola.Tds.Protocol.DataTypes;
using Chiola.Tds.Protocol.Framing;

namespace Chiola.Tds.Protocol.Tokens;

internal sealed class ColumnFormat
{
    public string Name { get; init; } = string.Empty;
    public byte TypeByte { get; init; }
    public TdsDataType Type => (TdsDataType)TypeByte;
    public int? MaxLength { get; init; }
    public byte Precision { get; init; }
    public byte Scale { get; init; }
}

/// <summary>
/// TDS_ROWFMT (0xEE, valor real observado contra ASE 16.1 — no 0x61/ROWFMT2 como sugeriría cierta
/// documentación). Layout reconstruido empíricamente (ver docs/protocol-notes.md): reservado(2) +
/// length(2,BE, cubre desde columnCount en adelante, SIN contar los 2 bytes "unknown" previos) +
/// unknown(2, siempre visto en cero) + columnCount(2,BE) + por columna: nameLength(1) + name(N,
/// charset-aware) + usertype(4,BE) + status(1) + type(1) + cola específica del tipo (variable-length:
/// maxLength(1); numeric/decimal: storageLength(1)+precision(1)+scale(1); todos: localeInfoLength(1)
/// +locale bytes al final).
///
/// El campo de nombre se pasó por alto en la primera pasada (Fase A3/A4): las 3 queries usadas para
/// reconstruir el layout ahí seleccionaban expresiones/literales sin alias (<c>SELECT 1</c>,
/// <c>SELECT 'hello'</c>, etc.), donde <c>nameLength=0</c> — coincidencialmente el conteo total de
/// bytes cuadraba igual porque el layout asumido entonces (status(2)+usertype(4)) sumaba los mismos 6
/// bytes que el real (nameLength(1)+usertype(4)+status(1)) para nameLength=0. Se rompió recién al
/// probar contra columnas con nombre real (<c>SELECT id, name FROM tabla</c> — Fase D,
/// <c>AdoNetSurfaceTests</c>): el nombre corrido desalineaba todo lo que seguía. Confirmado con un
/// dump de bytes crudo contrastando contra los tipos/anchos declarados en el <c>CREATE TABLE</c> (ver
/// docs/protocol-notes.md).
/// </summary>
internal sealed class RowFormatToken
{
    public IReadOnlyList<ColumnFormat> Columns { get; private init; } = Array.Empty<ColumnFormat>();

    public static async Task<RowFormatToken> ReadAsync(TdsPacketReader reader, Encoding encoding, CancellationToken ct = default)
    {
        _ = await reader.ReadBytesAsync(2, ct).ConfigureAwait(false); // reservado/sin identificar
        _ = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false); // length (BE) — no hace falta para iterar, columnCount ya delimita
        _ = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false); // sin identificar, siempre visto en cero

        var columnCount = await reader.ReadUInt16BEAsync(ct).ConfigureAwait(false);
        var columns = new List<ColumnFormat>(columnCount);
        for (var i = 0; i < columnCount; i++)
            columns.Add(await ReadColumnAsync(reader, encoding, ct).ConfigureAwait(false));

        return new RowFormatToken { Columns = columns };
    }

    private static async Task<ColumnFormat> ReadColumnAsync(TdsPacketReader reader, Encoding encoding, CancellationToken ct)
    {
        var nameLength = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var name = nameLength > 0
            ? await reader.ReadFixedStringAsync(nameLength, encoding, ct).ConfigureAwait(false)
            : string.Empty;

        _ = await reader.ReadUInt32BEAsync(ct).ConfigureAwait(false); // usertype
        _ = await reader.ReadByteAsync(ct).ConfigureAwait(false); // status
        var typeByte = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var type = (TdsDataType)typeByte;

        int? maxLength = null;
        byte precision = 0;
        byte scale = 0;

        switch (type)
        {
            // Tipos de ancho variable (o "N"/nullable, que reusan el mismo campo maxLength para
            // indicar el ancho concreto configurado) — confirmado empíricamente: mismo formato de
            // cola para VarChar/Char/Binary/VarBinary/IntN.
            case TdsDataType.VarChar:
            case TdsDataType.Char:
            case TdsDataType.Binary:
            case TdsDataType.VarBinary:
            case TdsDataType.IntN:
                maxLength = await reader.ReadByteAsync(ct).ConfigureAwait(false);
                break;

            case TdsDataType.Decimal:
            case TdsDataType.Numeric:
                _ = await reader.ReadByteAsync(ct).ConfigureAwait(false); // storageLength declarado por el formato
                precision = await reader.ReadByteAsync(ct).ConfigureAwait(false);
                scale = await reader.ReadByteAsync(ct).ConfigureAwait(false);
                break;
        }

        await SkipLocaleInfoAsync(reader, ct).ConfigureAwait(false);

        return new ColumnFormat { Name = name, TypeByte = typeByte, MaxLength = maxLength, Precision = precision, Scale = scale };
    }

    private static async Task SkipLocaleInfoAsync(TdsPacketReader reader, CancellationToken ct)
    {
        var localeLength = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        if (localeLength > 0)
            _ = await reader.ReadBytesAsync(localeLength, ct).ConfigureAwait(false);
    }
}
