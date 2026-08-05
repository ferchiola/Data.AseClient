using System.Diagnostics;
using System.Globalization;
using System.Text;
using Chiola.Tds.Protocol.Framing;
using Chiola.Tds.Protocol.Tokens;

namespace Chiola.Tds.Protocol.Login;

/// <summary>
/// Construye y envía el paquete TDS_LOGIN (buffer type 2) para TDS 4.2/5.0. Layout de 589 bytes
/// verificado campo por campo contra la documentación de FreeTDS (freetds.org/tds.html, sección
/// "TDS 4.2 &amp; 5.0 Login Packet") — ver <c>docs/protocol-notes.md</c> para el detalle completo,
/// incluidas las regiones "magic" sin documentar (se dejan en cero) y la única con valor conocido
/// (magic9 = 1).
/// </summary>
internal static class LoginRequest
{
    private const int MaxName = 30; // TDS_MAXNAME
    private const int ProgramNameLength = 10; // TDS_PROGNLEN
    private const int PacketSizeFieldLength = 6; // TDS_PKTLEN

    private const string LibraryName = "Chiola.Tds";
    private const short DriverVersionMajor = 0;
    private const short DriverVersionMinor = 1;

    /// <summary>
    /// Encoding para los campos de texto del propio paquete de login (hostname, usuario, password,
    /// nombres de servidor/app) — se usa ASCII a propósito: todavía no conocemos el charset real del
    /// servidor (recién lo confirma el ENVCHANGE de la respuesta), y estos campos son ASCII-safe en
    /// la práctica.
    /// </summary>
    private static readonly Encoding LoginFieldEncoding = Encoding.ASCII;

    public static Task SendAsync(Stream stream, TdsConnectionOptions options, CancellationToken ct = default)
    {
        var writer = new TdsPacketWriter();

        WriteLoginString(writer, Environment.MachineName, MaxName);
        WriteLoginString(writer, options.Username, MaxName);
        WriteLoginString(writer, options.Password, MaxName);
        WriteLoginString(writer, GetProcessId(), MaxName);

        WriteZeros(writer, 6); // magic1 — sin documentar
        writer.WriteByte(0); // bulk_copy — sin efecto observado (ver docs/protocol-notes.md, BCP MVP scope: no es esto lo que gatea "insert bulk")
        WriteZeros(writer, 9); // magic2 — sin documentar

        WriteLoginString(writer, options.ApplicationName, MaxName);
        WriteLoginString(writer, options.ServerName, MaxName);

        writer.WriteByte(0); // magic3 — sin documentar, "0" según FreeTDS
        writer.WriteByte(0); // password2_length — no usamos password extendida
        WriteZeros(writer, MaxName); // password2
        WriteZeros(writer, 223); // magic4 — sin documentar
        writer.WriteByte(0); // password2_length_plus2

        writer.WriteInt16LE(5); // major_version (TDS 5.0)
        writer.WriteInt16LE(0); // minor_version

        WriteLoginString(writer, LibraryName, ProgramNameLength);

        writer.WriteInt16LE(DriverVersionMajor);
        writer.WriteInt16LE(DriverVersionMinor);
        WriteZeros(writer, 3); // magic6 — sin documentar (FreeTDS especula que podría ser un bitset)

        WriteLoginString(writer, options.Language, MaxName);

        writer.WriteByte(0); // magic7 — sin documentar
        writer.WriteInt16LE(0); // old_secure
        writer.WriteByte(0); // encrypted — no soportamos login encriptado
        writer.WriteByte(0); // magic8 — sin documentar
        WriteZeros(writer, 9); // sec_spare

        // El campo charset se deja vacío a propósito salvo override explícito — así el servidor
        // reporta su charset real vía ENVCHANGE en la respuesta en vez de que asumamos uno.
        WriteLoginString(writer, options.Charset ?? string.Empty, MaxName);

        writer.WriteByte(1); // magic9 — único "magic" con valor documentado (constante = 1)

        WriteLoginString(writer, options.PacketSize.ToString(CultureInfo.InvariantCulture), PacketSizeFieldLength);

        WriteZeros(writer, 25); // magic10 — sin documentar, ni siquiera por los mantenedores de FreeTDS

        WriteCapabilityToken(writer);

        return writer.FlushAsync(stream, BufferType.Login, options.PacketSize, ct);
    }

    private static void WriteLoginString(TdsPacketWriter writer, string value, int fieldWidth)
    {
        value ??= string.Empty;
        var actualLength = (byte)Math.Min(LoginFieldEncoding.GetByteCount(value), fieldWidth);
        writer.WriteFixedString(value, fieldWidth, LoginFieldEncoding);
        writer.WriteByte(actualLength);
    }

    private static void WriteZeros(TdsPacketWriter writer, int count) => writer.WriteBytes(new byte[count]);

    private static string GetProcessId()
    {
        // Environment.ProcessId no existe en netstandard2.0 (llegó en .NET 5) — Process.GetCurrentProcess()
        // funciona en ambos TFM, a costa de abrir un handle al proceso actual (solo se llama una vez, al loguear).
        try
        {
            using var process = Process.GetCurrentProcess();
            return process.Id.ToString(CultureInfo.InvariantCulture);
        }
        catch
        {
            return "0";
        }
    }

    /// <summary>
    /// TDS_CAPABILITY embebido al final del mismo mensaje lógico de login. Los 10 bytes de cada
    /// bitmask (request/response) son los mismos valores "conservadores y ampliamente compatibles"
    /// que usan otros drivers TDS maduros contra Sybase (confirmados vía jTDS) — no inventados a
    /// mano, ya que el significado bit a bit no está públicamente documentado con detalle.
    /// </summary>
    private static void WriteCapabilityToken(TdsPacketWriter writer)
    {
        var requestBlock = new byte[] { 0x01, 0x0A, 0x03, 0x84, 0x0E, 0xEF, 0x65, 0x7F, 0xFF, 0xFF, 0xFF, 0xD6 };
        var responseBlock = new byte[] { 0x02, 0x0A, 0x00, 0x02, 0x00, 0x07, 0x9E, 0x06, 0x48, 0x00, 0x00, 0x00 };

        writer.WriteByte((byte)TokenType.Capability);
        writer.WriteUInt16LE((ushort)(requestBlock.Length + responseBlock.Length));
        writer.WriteBytes(requestBlock);
        writer.WriteBytes(responseBlock);
    }
}
