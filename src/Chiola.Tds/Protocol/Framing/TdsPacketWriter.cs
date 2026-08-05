using System.Text;
using Chiola.Tds.Network;

namespace Chiola.Tds.Protocol.Framing;

/// <summary>
/// Acumula el cuerpo de un mensaje lógico TDS y lo fragmenta en paquetes físicos al tamaño
/// negociado, marcando <see cref="BufferStatus.EndOfMessage"/> en el último. Un mensaje vacío
/// (ej. logout) igual produce un paquete físico — solo con el header, sin payload.
/// </summary>
internal sealed class TdsPacketWriter
{
    private readonly List<byte> _body = new();

    public TdsPacketWriter WriteByte(byte value)
    {
        _body.Add(value);
        return this;
    }

    public TdsPacketWriter WriteUInt16LE(ushort value)
    {
        _body.Add((byte)(value & 0xFF));
        _body.Add((byte)((value >> 8) & 0xFF));
        return this;
    }

    public TdsPacketWriter WriteInt16LE(short value) => WriteUInt16LE(unchecked((ushort)value));

    public TdsPacketWriter WriteUInt32LE(uint value)
    {
        _body.Add((byte)(value & 0xFF));
        _body.Add((byte)((value >> 8) & 0xFF));
        _body.Add((byte)((value >> 16) & 0xFF));
        _body.Add((byte)((value >> 24) & 0xFF));
        return this;
    }

    public TdsPacketWriter WriteInt32LE(int value) => WriteUInt32LE(unchecked((uint)value));

    public TdsPacketWriter WriteBytes(byte[] bytes)
    {
        _body.AddRange(bytes);
        return this;
    }

    /// <summary>Escribe <paramref name="value"/> codificado con <paramref name="encoding"/>, con padding/truncado a exactamente <paramref name="byteLength"/> bytes.</summary>
    public TdsPacketWriter WriteFixedString(string value, int byteLength, Encoding encoding, byte padByte = 0x00)
    {
        var encoded = encoding.GetBytes(value ?? string.Empty);
        var buffer = new byte[byteLength];
        if (padByte != 0x00)
        {
            for (var i = 0; i < byteLength; i++) buffer[i] = padByte;
        }

        Array.Copy(encoded, buffer, Math.Min(encoded.Length, byteLength));
        return WriteBytes(buffer);
    }

    /// <summary>Escribe un byte de longitud seguido de los bytes dados (máximo 255 bytes).</summary>
    public TdsPacketWriter WriteLengthPrefixedBytes(byte[] bytes)
    {
        if (bytes.Length > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(bytes), "No puede superar 255 bytes para un prefijo de longitud de 1 byte.");
        WriteByte((byte)bytes.Length);
        return WriteBytes(bytes);
    }

    /// <summary>Fragmenta el cuerpo acumulado en paquetes físicos de a lo sumo <paramref name="packetSize"/> bytes (header incluido) y los envía. Limpia el cuerpo acumulado al terminar.</summary>
    public async Task FlushAsync(Stream stream, BufferType type, int packetSize, CancellationToken ct = default)
    {
        if (packetSize <= 8)
            throw new ArgumentOutOfRangeException(nameof(packetSize), "El tamaño de paquete debe ser mayor a 8 bytes (el header).");

        var body = _body.ToArray();
        _body.Clear();

        var maxPayload = packetSize - 8;
        var offset = 0;
        var packetId = (byte)1;
        var header = new byte[8];

        do
        {
            var chunkLength = Math.Min(maxPayload, body.Length - offset);
            var isLast = offset + chunkLength >= body.Length;

            header[0] = (byte)type;
            header[1] = (byte)(isLast ? BufferStatus.EndOfMessage : BufferStatus.None);
            var totalLength = (ushort)(chunkLength + 8);
            header[2] = (byte)(totalLength >> 8);
            header[3] = (byte)(totalLength & 0xFF);
            header[4] = 0;
            header[5] = 0;
            header[6] = packetId;
            header[7] = 0;

            await StreamCompat.WriteAsync(stream, header, 0, 8, ct).ConfigureAwait(false);
            if (chunkLength > 0)
                await StreamCompat.WriteAsync(stream, body, offset, chunkLength, ct).ConfigureAwait(false);

            offset += chunkLength;
            packetId++;
        } while (offset < body.Length);

        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}
