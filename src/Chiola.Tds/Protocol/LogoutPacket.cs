using Chiola.Tds.Protocol.Framing;

namespace Chiola.Tds.Protocol;

/// <summary>
/// TDS_BUF_LOGOUT — mensaje de cuerpo vacío, un único paquete físico con <c>Length=8</c> (solo
/// header) y <see cref="BufferStatus.EndOfMessage"/>. No se espera ninguna respuesta del servidor
/// después de mandarlo — ASE cierra su lado al recibirlo.
/// </summary>
internal static class LogoutPacket
{
    public static Task SendAsync(Stream stream, int packetSize, CancellationToken ct = default)
    {
        var writer = new TdsPacketWriter();
        return writer.FlushAsync(stream, BufferType.Logout, packetSize, ct);
    }
}
