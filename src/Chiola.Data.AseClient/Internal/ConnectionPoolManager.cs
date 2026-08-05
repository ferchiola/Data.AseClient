using System.Collections.Concurrent;

namespace Chiola.Data.AseClient.Internal;

/// <summary>
/// Registro estático de pools por connection string — equivalente al <c>ConnectionPoolManager</c>
/// del driver original. Cada entrada es un <see cref="ConnectionPool"/> real (generación + barrido
/// idle) salvo que <c>Pooling=false</c> en el connection string, en cuyo caso es un
/// <see cref="NoOpConnectionPool"/> (abre/cierra directo, sin cachear nada).
/// </summary>
internal sealed class ConnectionPoolManager
{
    public static readonly ConnectionPoolManager Instance = new();

    private readonly ConcurrentDictionary<string, IConnectionPool> _pools = new();

    private ConnectionPoolManager()
    {
    }

    public IConnectionPool GetPool(string connectionString, ConnectionParameters parameters) =>
        _pools.GetOrAdd(connectionString ?? string.Empty, _ => parameters.Pooling
            ? new ConnectionPool(parameters.ConnectionIdleTimeout, parameters.ConnectionLifetime)
            : new NoOpConnectionPool());

    public void ClearPool(string connectionString)
    {
        if (_pools.TryGetValue(connectionString ?? string.Empty, out var pool))
            pool.Clear();
    }

    public void ClearAllPools()
    {
        foreach (var pool in _pools.Values) pool.Clear();
    }
}
