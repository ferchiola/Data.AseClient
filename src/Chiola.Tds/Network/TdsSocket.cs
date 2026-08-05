using System.Net.Sockets;

namespace Chiola.Tds.Network;

/// <summary>
/// Conexión TCP cruda hacia el servidor ASE. Sin ninguna semántica TDS — eso vive en las capas
/// de framing/protocolo que consumen <see cref="Stream"/>.
/// </summary>
internal sealed class TdsSocket : IDisposable
{
    private readonly TcpClient _client;

    private TdsSocket(TcpClient client)
    {
        _client = client;
        Stream = client.GetStream();
    }

    public Stream Stream { get; }

    /// <summary>
    /// Conecta con timeout. <see cref="TcpClient"/> en netstandard2.0 no tiene un overload de
    /// <c>ConnectAsync</c> con <see cref="CancellationToken"/>, así que el timeout se implementa
    /// corriendo el connect en paralelo con un <see cref="Task.Delay(TimeSpan,CancellationToken)"/>
    /// — funciona igual en ambos TFM.
    /// </summary>
    public static async Task<TdsSocket> ConnectAsync(string host, int port, TimeSpan connectTimeout, CancellationToken ct = default)
    {
        var client = new TcpClient();
        try
        {
            var connectTask = client.ConnectAsync(host, port);
            var timeoutTask = Task.Delay(connectTimeout, ct);
            var completed = await Task.WhenAny(connectTask, timeoutTask).ConfigureAwait(false);
            if (completed == timeoutTask)
            {
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException($"No se pudo conectar a {host}:{port} dentro de {connectTimeout}.");
            }

            await connectTask.ConfigureAwait(false); // observar excepción de conexión, si la hubo
        }
        catch
        {
            client.Dispose();
            throw;
        }

        client.NoDelay = true;
        return new TdsSocket(client);
    }

    public void Dispose()
    {
        Stream.Dispose();
        _client.Dispose();
    }
}
