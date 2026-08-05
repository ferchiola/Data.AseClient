using System.Text;
using Chiola.Tds.Protocol.Framing;

namespace Chiola.Tds.Protocol;

/// <summary>TDS_BUF_LANGUAGE — SQL crudo como cuerpo del mensaje, sin token wrapper. Confirmado contra ASE 16.1 real.</summary>
internal static class LanguagePacket
{
    public static Task SendAsync(Stream stream, string sqlText, Encoding encoding, int packetSize, CancellationToken ct = default)
    {
        var writer = new TdsPacketWriter();
        writer.WriteBytes(encoding.GetBytes(sqlText));
        return writer.FlushAsync(stream, BufferType.Language, packetSize, ct);
    }
}
