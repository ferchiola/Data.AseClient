using System.Globalization;

namespace Chiola.Data.AseClient.Internal;

/// <summary>
/// Formatea un valor .NET como literal SQL seguro para sustituir un <c>@parametro</c> en el texto de
/// un comando — la parametrización de esta fase es "del lado del cliente" (ver protocol-notes.md,
/// decisión explícita del usuario: RPC binario nativo queda para más adelante si hace falta). Todo
/// string pasa por acá, nunca por concatenación directa — es la única puerta de escape de valores
/// hacia el SQL que se manda al servidor.
/// </summary>
internal static class SqlLiteralFormatter
{
    public static string Format(object? value, AseDbType? aseDbType)
    {
        if (value is null || value is DBNull) return "NULL";

        if (aseDbType == AseDbType.Guid)
        {
            var guid = value switch
            {
                Guid g => g,
                byte[] bytes when bytes.Length == 16 => new Guid(bytes),
                _ => throw new InvalidCastException($"No se puede convertir {value.GetType()} a Guid para AseDbType.Guid."),
            };
            return FormatBinary(guid.ToByteArray());
        }

        return value switch
        {
            bool b => b ? "1" : "0",
            byte or sbyte or short or ushort or int or uint or long or ulong =>
                Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0",
            float f => f.ToString("R", CultureInfo.InvariantCulture),
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            decimal m => m.ToString(CultureInfo.InvariantCulture),
            DateTime dt => $"'{dt:yyyy-MM-dd HH:mm:ss.fff}'",
            byte[] bytes => FormatBinary(bytes),
            Guid g => FormatBinary(g.ToByteArray()),
            string s => FormatString(s),
            char c => FormatString(c.ToString()),
            _ => throw new NotSupportedException($"Tipo de parámetro no soportado: {value.GetType()}."),
        };
    }

    private static string FormatString(string value) => "'" + value.Replace("'", "''") + "'";

    private static string FormatBinary(byte[] bytes)
    {
        if (bytes.Length == 0) return "0x";
        var chars = new char[2 + (bytes.Length * 2)];
        chars[0] = '0';
        chars[1] = 'x';
        for (var i = 0; i < bytes.Length; i++)
        {
            var b = bytes[i];
            chars[2 + (i * 2)] = GetHexNibble(b >> 4);
            chars[3 + (i * 2)] = GetHexNibble(b & 0xF);
        }

        return new string(chars);
    }

    private static char GetHexNibble(int nibble) => (char)(nibble < 10 ? '0' + nibble : 'A' + nibble - 10);
}
