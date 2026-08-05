using System.Text;
using Chiola.Tds.Network;

namespace Chiola.Tds.Protocol.Framing;

/// <summary>
/// Reensambla paquetes físicos TDS en un cursor forward-only sobre el mensaje lógico, pidiendo el
/// siguiente paquete físico de forma transparente cuando hace falta más data y el anterior no traía
/// <see cref="BufferStatus.EndOfMessage"/>. Un campo puede perfectamente spannear dos paquetes
/// físicos — por eso los bytes no consumidos se acumulan en <see cref="_pending"/> en vez de
/// descartarse por paquete.
/// </summary>
internal sealed class TdsPacketReader
{
    private readonly Stream _stream;
    private readonly byte[] _headerBuffer = new byte[8];
    private readonly List<byte> _pending = new();
    private bool _eomReached;

    public TdsPacketReader(Stream stream)
    {
        _stream = stream;
    }

    public async Task<byte> ReadByteAsync(CancellationToken ct = default)
    {
        await EnsureAvailableAsync(1, ct).ConfigureAwait(false);
        var value = _pending[0];
        _pending.RemoveAt(0);
        return value;
    }

    public async Task<ushort> ReadUInt16LEAsync(CancellationToken ct = default)
    {
        await EnsureAvailableAsync(2, ct).ConfigureAwait(false);
        var value = (ushort)(_pending[0] | (_pending[1] << 8));
        _pending.RemoveRange(0, 2);
        return value;
    }

    public async Task<short> ReadInt16LEAsync(CancellationToken ct = default) => unchecked((short)await ReadUInt16LEAsync(ct).ConfigureAwait(false));

    /// <summary>
    /// Algunos campos de longitud de tokens "clásicos" de Sybase (ENVCHANGE, LOGINACK — confirmado
    /// empíricamente contra ASE 16.1 real) van en big-endian, a diferencia del resto del payload.
    /// Ver docs/protocol-notes.md.
    /// </summary>
    public async Task<ushort> ReadUInt16BEAsync(CancellationToken ct = default)
    {
        await EnsureAvailableAsync(2, ct).ConfigureAwait(false);
        var value = (ushort)((_pending[0] << 8) | _pending[1]);
        _pending.RemoveRange(0, 2);
        return value;
    }

    /// <summary>Ver <see cref="ReadUInt16BEAsync"/> — mismo caso, para campos de 4 bytes (ej. msgNumber/lineNumber de EED).</summary>
    public async Task<int> ReadInt32BEAsync(CancellationToken ct = default)
    {
        await EnsureAvailableAsync(4, ct).ConfigureAwait(false);
        var value = (_pending[0] << 24) | (_pending[1] << 16) | (_pending[2] << 8) | _pending[3];
        _pending.RemoveRange(0, 4);
        return value;
    }

    /// <summary>Ver <see cref="ReadUInt16BEAsync"/> — variante sin signo de <see cref="ReadInt32BEAsync"/> (ej. usertype de ROWFMT).</summary>
    public async Task<uint> ReadUInt32BEAsync(CancellationToken ct = default) => unchecked((uint)await ReadInt32BEAsync(ct).ConfigureAwait(false));

    public async Task<uint> ReadUInt32LEAsync(CancellationToken ct = default)
    {
        await EnsureAvailableAsync(4, ct).ConfigureAwait(false);
        var value = (uint)(_pending[0] | (_pending[1] << 8) | (_pending[2] << 16) | (_pending[3] << 24));
        _pending.RemoveRange(0, 4);
        return value;
    }

    public async Task<int> ReadInt32LEAsync(CancellationToken ct = default) => unchecked((int)await ReadUInt32LEAsync(ct).ConfigureAwait(false));

    public async Task<byte[]> ReadBytesAsync(int count, CancellationToken ct = default)
    {
        if (count == 0) return Array.Empty<byte>();
        await EnsureAvailableAsync(count, ct).ConfigureAwait(false);
        var result = _pending.GetRange(0, count).ToArray();
        _pending.RemoveRange(0, count);
        return result;
    }

    public async Task<string> ReadFixedStringAsync(int byteLength, Encoding encoding, CancellationToken ct = default)
    {
        var bytes = await ReadBytesAsync(byteLength, ct).ConfigureAwait(false);
        return encoding.GetString(bytes);
    }

    /// <summary>Lee un byte de longitud seguido de esa cantidad de bytes.</summary>
    public async Task<byte[]> ReadLengthPrefixedBytesAsync(CancellationToken ct = default)
    {
        var length = await ReadByteAsync(ct).ConfigureAwait(false);
        return await ReadBytesAsync(length, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// True si hay más bytes por leer en este mensaje lógico (pidiendo el próximo paquete físico
    /// si hace falta). False si ya se alcanzó el paquete con EOM y no quedan bytes sin consumir —
    /// en ese caso NO intenta leer un paquete nuevo: haría un read bloqueante esperando bytes que el
    /// servidor no manda hasta la próxima request del cliente (deadlock real, no cosmético — así se
    /// encontró este comportamiento, ver docs/protocol-notes.md).
    /// </summary>
    public async ValueTask<bool> HasMoreDataAsync(CancellationToken ct = default)
    {
        if (_pending.Count > 0) return true;
        if (_eomReached) return false;

        await FillBufferAsync(ct).ConfigureAwait(false);
        return _pending.Count > 0;
    }

    /// <summary>
    /// Hay que llamar esto al arrancar la lectura de la respuesta a un mensaje lógico nuevo (login,
    /// o cada ejecución de query) — limpia el estado de "fin de mensaje" que haya quedado del
    /// mensaje ANTERIOR en la misma conexión, para que <see cref="HasMoreDataAsync"/> no lo confunda
    /// con "este mensaje nuevo ya terminó" antes de leer ni un byte.
    /// </summary>
    public void BeginNewMessage() => _eomReached = false;

    private async Task EnsureAvailableAsync(int count, CancellationToken ct)
    {
        while (_pending.Count < count)
        {
            if (_eomReached)
                throw new InvalidOperationException("Se intentó leer más allá del fin del mensaje TDS.");
            if (!await FillBufferAsync(ct).ConfigureAwait(false))
                throw new IOException("La conexión TDS se cerró de forma inesperada mientras se leía un paquete.");
        }
    }

    /// <summary>
    /// Intenta leer un paquete físico nuevo. Devuelve false solo si el stream terminó "limpio" justo
    /// en el límite entre paquetes (0 bytes en el primer intento de leer el header de 8 bytes) — eso
    /// es la señal legítima de "no hay más paquetes todavía" que <see cref="HasMoreDataAsync"/> usa
    /// para no explotar al arrancar un mensaje lógico nuevo. Un corte a mitad de un header o de un
    /// payload sigue siendo un error real (conexión rota), no una señal de "no hay más".
    /// </summary>
    private async Task<bool> FillBufferAsync(CancellationToken ct)
    {
        var firstRead = await StreamCompat.ReadAsync(_stream, _headerBuffer, 0, 8, ct).ConfigureAwait(false);
        if (firstRead == 0) return false;
        if (firstRead < 8)
            await ReadExactAsync(_headerBuffer, firstRead, 8 - firstRead, ct).ConfigureAwait(false);

        var status = (BufferStatus)_headerBuffer[1];
        var length = (ushort)((_headerBuffer[2] << 8) | _headerBuffer[3]); // Length es big-endian en el header
        var payloadLength = length - 8;

        if (payloadLength > 0)
        {
            var payload = new byte[payloadLength];
            await ReadExactAsync(payload, 0, payloadLength, ct).ConfigureAwait(false);
            _pending.AddRange(payload);
        }

        _eomReached = (status & BufferStatus.EndOfMessage) != 0;
        return true;
    }

    private async Task ReadExactAsync(byte[] buffer, int offset, int count, CancellationToken ct)
    {
        var totalRead = 0;
        while (totalRead < count)
        {
            var read = await StreamCompat.ReadAsync(_stream, buffer, offset + totalRead, count - totalRead, ct).ConfigureAwait(false);
            if (read == 0)
                throw new IOException("La conexión TDS se cerró de forma inesperada mientras se leía un paquete.");
            totalRead += read;
        }
    }
}
