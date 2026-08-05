using System.Text;
using Chiola.Tds.Protocol.Framing;

namespace Chiola.Tds.Tests.Protocol.Framing;

public class PacketFramingTests
{
    [Fact]
    public async Task Roundtrip_SinglePacket_WriterToReader()
    {
        var writer = new TdsPacketWriter();
        writer.WriteByte(0x2A)
            .WriteUInt16LE(0x1234)
            .WriteUInt32LE(0xDEADBEEF)
            .WriteFixedString("hola", 8, Encoding.ASCII)
            .WriteLengthPrefixedBytes(new byte[] { 1, 2, 3 });

        using var stream = new MemoryStream();
        await writer.FlushAsync(stream, BufferType.Normal, packetSize: 512);

        stream.Position = 0;
        var reader = new TdsPacketReader(stream);

        Assert.Equal(0x2A, await reader.ReadByteAsync());
        Assert.Equal(0x1234, await reader.ReadUInt16LEAsync());
        Assert.Equal(0xDEADBEEFu, await reader.ReadUInt32LEAsync());
        Assert.Equal("hola\0\0\0\0", await reader.ReadFixedStringAsync(8, Encoding.ASCII));
        Assert.Equal(new byte[] { 1, 2, 3 }, await reader.ReadLengthPrefixedBytesAsync());
        Assert.False(await reader.HasMoreDataAsync());
    }

    [Fact]
    public async Task Roundtrip_MultiPacket_ReassemblesAcrossPacketBoundaries()
    {
        // Cuerpo de 1000 bytes con un packetSize chico (16: 8 de header + 8 de payload por paquete)
        // fuerza que un mismo entero de 4 bytes quede partido entre dos paquetes físicos distintos.
        var expected = new byte[1000];
        for (var i = 0; i < expected.Length; i++) expected[i] = (byte)(i % 256);

        var writer = new TdsPacketWriter();
        writer.WriteBytes(expected);

        using var stream = new MemoryStream();
        await writer.FlushAsync(stream, BufferType.Normal, packetSize: 16);

        // Confirma que realmente se fragmentó en más de un paquete físico.
        var physicalPacketCount = (int)Math.Ceiling(expected.Length / 8.0);
        Assert.True(stream.Length > expected.Length + 8, "Se esperaba más de un header de paquete físico.");
        Assert.Equal(physicalPacketCount * 8 + expected.Length, stream.Length);

        stream.Position = 0;
        var reader = new TdsPacketReader(stream);
        var actual = await reader.ReadBytesAsync(expected.Length);

        Assert.Equal(expected, actual);
        Assert.False(await reader.HasMoreDataAsync());
    }

    [Fact]
    public async Task Flush_EmptyBody_WritesSinglePacketWithOnlyHeader()
    {
        var writer = new TdsPacketWriter();

        using var stream = new MemoryStream();
        await writer.FlushAsync(stream, BufferType.Logout, packetSize: 512);

        Assert.Equal(8, stream.Length);
        var header = stream.ToArray();
        Assert.Equal((byte)BufferType.Logout, header[0]);
        Assert.Equal((byte)BufferStatus.EndOfMessage, header[1]);
        Assert.Equal(8, (header[2] << 8) | header[3]);
    }

    [Fact]
    public async Task ReadPastEndOfMessage_Throws()
    {
        var writer = new TdsPacketWriter();
        writer.WriteByte(0x01);

        using var stream = new MemoryStream();
        await writer.FlushAsync(stream, BufferType.Normal, packetSize: 512);
        stream.Position = 0;

        var reader = new TdsPacketReader(stream);
        await reader.ReadByteAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadByteAsync());
    }
}
