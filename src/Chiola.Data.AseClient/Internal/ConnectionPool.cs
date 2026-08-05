using Chiola.Tds;

namespace Chiola.Data.AseClient.Internal;

/// <summary>
/// Pool real con patrón de "generación" — mismo criterio que <c>SqlConnection.ClearPool()</c> usa
/// internamente. <see cref="Clear"/> bumpea la generación y descarta las conexiones idle de
/// inmediato; las que están en uso en ese momento no se pueden interrumpir, pero quedan marcadas
/// (por la generación con la que salieron) para cerrarse — no repoolearse — la próxima vez que se
/// liberen. Un <see cref="Timer"/> barre conexiones idle vencidas por <see cref="_idleTimeout"/>/
/// <see cref="_connectionLifetime"/> sin esperar a que alguien las vuelva a pedir.
/// </summary>
internal sealed class ConnectionPool : IConnectionPool, IDisposable
{
    private sealed class Entry
    {
        public Entry(TdsConnection connection, int generation)
        {
            Connection = connection;
            Generation = generation;
            CreatedUtc = DateTime.UtcNow;
            LastActiveUtc = DateTime.UtcNow;
        }

        public TdsConnection Connection { get; }
        public int Generation { get; }
        public DateTime CreatedUtc { get; }
        public DateTime LastActiveUtc { get; set; }
    }

    private static readonly TimeSpan MinSweepInterval = TimeSpan.FromSeconds(2);

    private readonly object _mutex = new();
    private readonly List<Entry> _idle = new();
    private readonly Dictionary<TdsConnection, Entry> _inUse = new();
    private readonly TimeSpan? _idleTimeout;
    private readonly TimeSpan? _connectionLifetime;
    private readonly Timer? _sweepTimer;
    private int _generation;
    private bool _disposed;

    public ConnectionPool(TimeSpan? idleTimeout, TimeSpan? connectionLifetime)
    {
        _idleTimeout = idleTimeout is { } i && i > TimeSpan.Zero ? i : null;
        _connectionLifetime = connectionLifetime is { } l && l > TimeSpan.Zero ? l : null;

        if (_idleTimeout.HasValue || _connectionLifetime.HasValue)
            _sweepTimer = new Timer(_ => _ = SweepAsync(), null, ComputeSweepInterval(), Timeout.InfiniteTimeSpan);
    }

    /// <summary>Cantidad de conexiones idle disponibles ahora mismo — expuesto para diagnóstico/tests.</summary>
    public int IdleCount
    {
        get { lock (_mutex) return _idle.Count; }
    }

    /// <summary>Idle + en uso — expuesto para diagnóstico/tests.</summary>
    public int TotalCount
    {
        get { lock (_mutex) return _idle.Count + _inUse.Count; }
    }

    public async Task<TdsConnection> ReserveAsync(TdsConnectionOptions options, CancellationToken ct)
    {
        while (true)
        {
            Entry? candidate = null;
            lock (_mutex)
            {
                if (_idle.Count > 0)
                {
                    candidate = _idle[_idle.Count - 1];
                    _idle.RemoveAt(_idle.Count - 1);
                }
            }

            if (candidate is null) break;

            if (IsExpired(candidate) || candidate.Generation != Volatile.Read(ref _generation))
            {
                await SafeDisposeAsync(candidate.Connection).ConfigureAwait(false);
                continue;
            }

            lock (_mutex) { _inUse[candidate.Connection] = candidate; }
            return candidate.Connection;
        }

        // Todo el código posterior al login (acá no hay ninguno más — ChangeDatabase/SetTextSize
        // quedan del lado de AseConnection.OpenAsync) que pudiera fallar debe garantizar que la
        // conexión recién creada no quede sin dueño — por eso el try/finally: si algo entre el
        // login y el momento de registrarla en _inUse tira, igual se cierra acá mismo.
        var connection = await TdsConnection.ConnectAsync(options, ct).ConfigureAwait(false);
        try
        {
            var entry = new Entry(connection, Volatile.Read(ref _generation));
            lock (_mutex) { _inUse[connection] = entry; }
            return connection;
        }
        catch
        {
            await SafeDisposeAsync(connection).ConfigureAwait(false);
            throw;
        }
    }

    public async Task ReleaseAsync(TdsConnection connection, CancellationToken ct)
    {
        Entry? entry;
        lock (_mutex)
        {
            if (_inUse.TryGetValue(connection, out entry))
                _inUse.Remove(connection);
        }

        entry ??= new Entry(connection, Volatile.Read(ref _generation));

        var stale = entry.Generation != Volatile.Read(ref _generation);
        if (stale || IsExpired(entry))
        {
            await SafeDisposeAsync(connection).ConfigureAwait(false);
            return;
        }

        entry.LastActiveUtc = DateTime.UtcNow;
        lock (_mutex) { _idle.Add(entry); }
    }

    public async Task DiscardAsync(TdsConnection connection, CancellationToken ct)
    {
        lock (_mutex) { _inUse.Remove(connection); }
        await SafeDisposeAsync(connection).ConfigureAwait(false);
    }

    /// <summary>
    /// Bumpea la generación (así cualquier conexión en uso en este momento se cierra sola al
    /// liberarse, en vez de volver al pool) y descarta las idle ya mismo. Sync por contrato — mismo
    /// criterio que <c>SqlConnection.ClearPool()</c> — el dispose real de cada conexión se dispara en
    /// background.
    /// </summary>
    public void Clear()
    {
        List<Entry> toDispose;
        lock (_mutex)
        {
            _generation++;
            toDispose = new List<Entry>(_idle);
            _idle.Clear();
        }

        foreach (var entry in toDispose)
            _ = SafeDisposeAsync(entry.Connection);
    }

    private bool IsExpired(Entry entry)
    {
        var now = DateTime.UtcNow;
        if (_idleTimeout is { } idle && now - entry.LastActiveUtc >= idle) return true;
        if (_connectionLifetime is { } lifetime && now - entry.CreatedUtc >= lifetime) return true;
        return false;
    }

    private static async Task SafeDisposeAsync(TdsConnection connection)
    {
        try
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // best-effort — nunca debe tirar una excepción hacia el caller de Reserve/Release/Clear.
        }
    }

    private TimeSpan ComputeSweepInterval()
    {
        TimeSpan smallest;
        if (_idleTimeout.HasValue && _connectionLifetime.HasValue)
            smallest = _idleTimeout.Value < _connectionLifetime.Value ? _idleTimeout.Value : _connectionLifetime.Value;
        else
            smallest = _idleTimeout ?? _connectionLifetime!.Value;

        var half = TimeSpan.FromTicks(smallest.Ticks / 2);
        return half < MinSweepInterval ? MinSweepInterval : half;
    }

    private async Task SweepAsync()
    {
        try
        {
            List<Entry> snapshot;
            lock (_mutex) { snapshot = new List<Entry>(_idle); }

            foreach (var entry in snapshot)
            {
                if (!IsExpired(entry)) continue;

                bool removed;
                lock (_mutex) { removed = _idle.Remove(entry); }
                if (removed) await SafeDisposeAsync(entry.Connection).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!_disposed)
            {
                try { _sweepTimer?.Change(ComputeSweepInterval(), Timeout.InfiniteTimeSpan); }
                catch (ObjectDisposedException) { /* se disparó justo cuando se estaba disponiendo el pool */ }
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _sweepTimer?.Dispose();
    }
}
