using System.Numerics;
using System.Text;
using Chiola.Tds.Protocol.DataTypes;
using Chiola.Tds.Protocol.Framing;

namespace Chiola.Tds.Protocol.Tokens;

/// <summary>
/// TDS_ROW (0xD1) — sin prefijo de longitud propio; se lee un valor por columna, según el formato ya
/// establecido por el <see cref="RowFormatToken"/> previo. Dos familias de formato confirmadas
/// empíricamente:
/// <list type="bullet">
/// <item>Tipos fijos no nulables (valores de literal/expresión, ej. <c>SELECT 1</c>): se leen N bytes
/// directos, sin prefijo de longitud — el ancho lo determina el tipo.</item>
/// <item>Tipos "N"/nullable (ej. <c>IntN</c>, que aparece incluso para un <c>SELECT NULL</c> sin
/// tabla de por medio): <c>length(1, 0=NULL)+valor(length bytes)</c>.</item>
/// </list>
/// Los valores numéricos van en <b>big-endian</b>, igual que las longitudes de los demás tokens —
/// no little-endian como el resto general del payload (ver docs/protocol-notes.md).
/// </summary>
internal static class RowToken
{
    public static async Task<object?[]> ReadAsync(TdsPacketReader reader, IReadOnlyList<ColumnFormat> columns, Encoding encoding, CancellationToken ct = default)
    {
        var values = new object?[columns.Count];
        for (var i = 0; i < columns.Count; i++)
            values[i] = await ReadValueAsync(reader, columns[i], encoding, ct).ConfigureAwait(false);

        return values;
    }

    private static Task<object?> ReadValueAsync(TdsPacketReader reader, ColumnFormat column, Encoding encoding, CancellationToken ct) =>
        column.Type switch
        {
            TdsDataType.Bit => ReadDirectAsync(reader, 1, b => (object)(b[0] != 0), ct),
            TdsDataType.Int1 => ReadDirectAsync(reader, 1, b => (object)b[0], ct),
            // Confirmado empíricamente: el valor de un SMALLINT (CAST de un literal) viaja en 4 bytes
            // en el wire, no 2 — a pesar de que el tipo declarado es SYBINT2. Probablemente ASE
            // promueve constantes chicas a un ancho común de 4 bytes para expresiones/CAST, aunque el
            // ROWFMT siga reportando el tipo "angosto" a efectos de metadata. Sin confirmar todavía
            // contra una columna real de tabla (no un literal) — pendiente Fase B.
            TdsDataType.Int2 => ReadDirectAsync(reader, 4, b => (object)(short)ToInt32BE(b), ct),
            TdsDataType.Int4 => ReadDirectAsync(reader, 4, b => (object)ToInt32BE(b), ct),
            TdsDataType.Real => ReadDirectAsync(reader, 4, b => (object)ToSingleBE(b), ct),
            // Float8 confirmado en 4 bytes (no 8, contra lo esperable) contra este server — ver protocol-notes.md.
            TdsDataType.Float8 => ReadDirectAsync(reader, 4, b => (object)(double)ToSingleBE(b), ct),
            TdsDataType.SmallMoney => ReadDirectAsync(reader, 4, b => (object)(ToInt32BE(b) / 10000m), ct),
            // Money comparte formato con SmallMoney en las muestras reales (mismo ancho) — valor sin confirmar del todo, ver protocol-notes.md.
            TdsDataType.Money => ReadDirectAsync(reader, 4, b => (object)(ToInt32BE(b) / 10000m), ct),
            TdsDataType.SmallDateTime => ReadDirectAsync(reader, 4, b => (object)ToSybaseDateTime(minutes: ToUInt16BE(b, 0), days: ToUInt16BE(b, 2)), ct),
            // DateTime completo: mismo layout que SmallDateTime, componente de minutos sin confirmar del todo (ver protocol-notes.md).
            TdsDataType.DateTime => ReadDirectAsync(reader, 4, b => (object)ToSybaseDateTime(minutes: ToUInt16BE(b, 0), days: ToUInt16BE(b, 2)), ct),
            TdsDataType.VarChar or TdsDataType.Char => ReadLengthPrefixedStringAsync(reader, encoding, ct),
            TdsDataType.Binary or TdsDataType.VarBinary => ReadLengthPrefixedBytesAsync(reader, ct),
            TdsDataType.Decimal or TdsDataType.Numeric => ReadDecimalAsync(reader, column, ct),
            TdsDataType.IntN => ReadIntNAsync(reader, ct),
            _ => throw new NotSupportedException(
                $"Tipo TDS 0x{column.TypeByte:X2} todavía no soportado (Text/Image y las variantes N de Float/Money/DateTime quedan para una fase posterior)."),
        };

    private static async Task<object?> ReadDirectAsync(TdsPacketReader reader, int byteCount, Func<byte[], object> convert, CancellationToken ct)
    {
        var bytes = await reader.ReadBytesAsync(byteCount, ct).ConfigureAwait(false);
        return convert(bytes);
    }

    private static async Task<object?> ReadLengthPrefixedStringAsync(TdsPacketReader reader, Encoding encoding, CancellationToken ct)
    {
        var length = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        return await reader.ReadFixedStringAsync(length, encoding, ct).ConfigureAwait(false);
    }

    private static async Task<object?> ReadLengthPrefixedBytesAsync(TdsPacketReader reader, CancellationToken ct)
    {
        var length = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        return await reader.ReadBytesAsync(length, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Familia "N"/nullable — confirmado con <c>SELECT NULL</c> (que ASE tipa como <c>IntN</c> de
    /// ancho 4): <c>length(1, 0=NULL)+valor</c>, donde el ancho leído (no el <c>maxLength</c> del
    /// formato) determina cómo interpretar los bytes.
    /// </summary>
    private static async Task<object?> ReadIntNAsync(TdsPacketReader reader, CancellationToken ct)
    {
        var length = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        if (length == 0) return null;

        var bytes = await reader.ReadBytesAsync(length, ct).ConfigureAwait(false);
        return length switch
        {
            1 => (object)bytes[0],
            2 => ToInt16BE(bytes),
            4 => ToInt32BE(bytes),
            _ => throw new NotSupportedException($"IntN de {length} bytes no soportado todavía."),
        };
    }

    /// <summary>
    /// Formato de wire confirmado empíricamente con el valor real "3.5" (precision=2, scale=1):
    /// 1 byte de longitud del valor que sigue (0 = NULL), 1 byte de signo (0 = positivo — el caso
    /// negativo se confirmó después con "-3.5", sign=1), y el resto como magnitud entera en
    /// big-endian a la que se le aplica <c>scale</c> decimales.
    /// </summary>
    private static async Task<object?> ReadDecimalAsync(TdsPacketReader reader, ColumnFormat column, CancellationToken ct)
    {
        var length = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        if (length == 0) return null;

        var sign = await reader.ReadByteAsync(ct).ConfigureAwait(false);
        var magnitudeBytes = await reader.ReadBytesAsync(length - 1, ct).ConfigureAwait(false);

        BigInteger magnitude = 0;
        foreach (var b in magnitudeBytes) magnitude = (magnitude << 8) | b;

        var value = (decimal)magnitude / (decimal)Math.Pow(10, column.Scale);
        return sign == 0 ? value : -value;
    }

    private static short ToInt16BE(byte[] b) => unchecked((short)ToUInt16BE(b, 0));

    private static ushort ToUInt16BE(byte[] b, int offset) => (ushort)((b[offset] << 8) | b[offset + 1]);

    private static int ToInt32BE(byte[] b) => (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];

    private static float ToSingleBE(byte[] b)
    {
        var be = new byte[4];
        Array.Copy(b, be, 4);
        if (BitConverter.IsLittleEndian) Array.Reverse(be);
        return BitConverter.ToSingle(be, 0);
    }

    /// <summary>Días desde 1900-01-01 + minutos desde medianoche — formato clásico Sybase smalldatetime.</summary>
    private static DateTime ToSybaseDateTime(ushort minutes, ushort days) =>
        new DateTime(1900, 1, 1).AddDays(days).AddMinutes(minutes);
}
