namespace Chiola.Tds.Network;

/// <summary>
/// Único punto de divergencia entre <c>net8.0</c> y <c>netstandard2.0</c> para I/O de streams.
/// netstandard2.0 no tiene los overloads de <see cref="Stream"/> basados en <c>Span/Memory</c>,
/// así que todo el resto del parser (framing, tokens) trabaja contra <c>byte[]</c>+offset+count
/// y llama acá — evita mantener dos implementaciones paralelas del parser para una diferencia
/// de performance que no importa en un driver cuyo cuello de botella es I/O de red.
/// </summary>
internal static class StreamCompat
{
#if NETSTANDARD2_0
    public static Task WriteAsync(Stream stream, byte[] buffer, int offset, int count, CancellationToken ct)
        => stream.WriteAsync(buffer, offset, count, ct);

    public static Task<int> ReadAsync(Stream stream, byte[] buffer, int offset, int count, CancellationToken ct)
        => stream.ReadAsync(buffer, offset, count, ct);
#else
    public static async ValueTask WriteAsync(Stream stream, byte[] buffer, int offset, int count, CancellationToken ct)
        => await stream.WriteAsync(buffer.AsMemory(offset, count), ct).ConfigureAwait(false);

    public static async ValueTask<int> ReadAsync(Stream stream, byte[] buffer, int offset, int count, CancellationToken ct)
        => await stream.ReadAsync(buffer.AsMemory(offset, count), ct).ConfigureAwait(false);
#endif
}
