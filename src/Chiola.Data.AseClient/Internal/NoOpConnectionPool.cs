using Chiola.Tds;

namespace Chiola.Data.AseClient.Internal;

/// <summary>
/// Sin pooling real todavía (Fase C) — abre una <see cref="TdsConnection"/> fresca en cada
/// <see cref="ReserveAsync"/> y la cierra (logout + socket) directo en <see cref="ReleaseAsync"/>.
/// </summary>
internal sealed class NoOpConnectionPool : IConnectionPool
{
    public Task<TdsConnection> ReserveAsync(TdsConnectionOptions options, CancellationToken ct) =>
        TdsConnection.ConnectAsync(options, ct);

    public async Task ReleaseAsync(TdsConnection connection, CancellationToken ct) =>
        await connection.DisposeAsync().ConfigureAwait(false);

    public Task DiscardAsync(TdsConnection connection, CancellationToken ct) => ReleaseAsync(connection, ct);

    public void Clear()
    {
        // Nada que limpiar — sin estado de pool real hasta la Fase C.
    }
}
