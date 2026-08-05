using System.Data;
using System.Data.Common;
using Chiola.Data.AseClient.Internal;
using Chiola.Tds;
using Chiola.Tds.Protocol.Logging;

namespace Chiola.Data.AseClient;

public sealed class AseConnection : DbConnection
{
    private string _connectionString = string.Empty;
    private ConnectionState _state = ConnectionState.Closed;
    private TdsConnection? _tds;
    private AseTransaction? _currentTransaction;
    private bool _isDoomed;

    public AseConnection()
    {
    }

    public AseConnection(string connectionString)
    {
        _connectionString = connectionString ?? string.Empty;
    }

    /// <summary>Logger opcional del protocolo — ver <see cref="ITdsLogger"/>. Ninguna instancia por defecto (no loguea).</summary>
    public ITdsLogger? Logger { get; set; }

    public event EventHandler<AseInfoMessageEventArgs>? InfoMessage;

    [System.ComponentModel.DefaultValue("")]
    public override string ConnectionString
    {
        get => _connectionString;
        set => _connectionString = value ?? string.Empty;
    }

    public override string Database => _tds?.Database ?? ConnectionParameters.Parse(_connectionString).Database;
    public override string DataSource => ConnectionParameters.Parse(_connectionString).Server;
    public override string ServerVersion => _tds?.ServerName ?? string.Empty;
    public override ConnectionState State => _state;

    public override void Open() => OpenAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (_state != ConnectionState.Closed)
            throw new InvalidOperationException($"La conexión ya está en estado {_state}.");

        ChangeState(ConnectionState.Connecting);

        var parameters = ConnectionParameters.Parse(_connectionString);
        var options = parameters.ToTdsOptions(Logger);
        var pool = ConnectionPoolManager.Instance.GetPool(_connectionString, parameters);

        TdsConnection? tds = null;
        try
        {
            tds = await pool.ReserveAsync(options, cancellationToken).ConfigureAwait(false);

            // El login TDS5 no tiene un campo real de "database" (ver docs/protocol-notes.md) — si se
            // pidió una explícita y difiere de la que ya quedó activa tras el login, se cambia acá. Si
            // la base no existe, esto tira y Open() falla — coherente con lo que un consumidor espera
            // de "Database=X" en el connection string.
            if (!string.IsNullOrEmpty(options.Database) &&
                !string.Equals(tds.Database, options.Database, StringComparison.OrdinalIgnoreCase))
            {
                await DrainAsync(tds.ExecuteAsync($"USE {options.Database}", cancellationToken)).ConfigureAwait(false);
                await tds.RefreshDatabaseAsync(cancellationToken).ConfigureAwait(false);
            }

            _tds = tds;
            ChangeState(ConnectionState.Open);
        }
        catch
        {
            // Bug #6 del driver original: un Open() fallido debe dejar el estado en Closed, nunca
            // colgado en Connecting/Broken. Bug #2 (fuga de conexión): si el login TCP/TDS se completó
            // pero un paso posterior (acá, el USE) falla, la conexión recién reservada se libera igual
            // — nunca queda colgada sin dueño ni sin logout. Ver docs/protocol-notes.md.
            if (tds is not null)
            {
                try
                {
                    // DiscardAsync, no ReleaseAsync: esta conexión falló DESPUÉS del login (ej. el USE
                    // de más arriba) — devolverla como "sana" la dejaría en el pool idle, disponible
                    // para el próximo Reserve() como si nada hubiera pasado. Ver docs/protocol-notes.md.
                    await pool.DiscardAsync(tds, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // best-effort — ya estamos manejando la excepción original.
                }
            }

            _tds = null;
            ChangeState(ConnectionState.Closed);
            throw;
        }
    }

    public override void Close() => CloseInternalAsync().GetAwaiter().GetResult();

    private async Task CloseInternalAsync()
    {
        if (_state == ConnectionState.Closed) return;

        try
        {
            if (_currentTransaction is { IsCompleted: false } tran)
                await tran.RollbackSilentlyAsync().ConfigureAwait(false);

            if (_tds is not null)
            {
                var parameters = ConnectionParameters.Parse(_connectionString);
                var pool = ConnectionPoolManager.Instance.GetPool(_connectionString, parameters);

                // Red de seguridad: si algo marcó esta conexión como "doomed" (una excepción durante
                // la ejecución de un comando que pudo haber dejado bytes sin leer en el wire — ver
                // AseCommand/AseDataReader y docs/protocol-notes.md), se descarta de verdad en vez de
                // volver al pool como si estuviera sana. El camino feliz ya drena el stream completo
                // incluso ante errores del servidor, así que esto debería ser un caso raro.
                if (_isDoomed)
                    await pool.DiscardAsync(_tds, CancellationToken.None).ConfigureAwait(false);
                else
                    await pool.ReleaseAsync(_tds, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _tds = null;
            _currentTransaction = null;
            _isDoomed = false;
            ChangeState(ConnectionState.Closed);
        }
    }

    public override void ChangeDatabase(string databaseName)
    {
        var tds = RequireTds();
        DrainAsync(tds.ExecuteAsync($"USE {databaseName}")).GetAwaiter().GetResult();
    }

    protected override DbCommand CreateDbCommand() => new AseCommand { AseConnection = this };

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
    {
        if (_state != ConnectionState.Open)
            throw new InvalidOperationException("La conexión debe estar abierta para iniciar una transacción.");
        if (_currentTransaction is not null)
            throw new InvalidOperationException("Ya hay una transacción activa en esta conexión — ASE no soporta transacciones anidadas independientes.");

        var transaction = new AseTransaction(this, isolationLevel);
        transaction.BeginInternal();
        _currentTransaction = transaction;
        return transaction;
    }

    internal TdsConnection RequireTds() =>
        _tds ?? throw new InvalidOperationException("La conexión no está abierta.");

    internal TdsConnection? RequireTdsOrNull() => _tds;

    /// <summary>
    /// Marca esta conexión para descarte real al cerrarla, en vez de devolverla al pool — usado
    /// cuando algo pudo haber dejado el stream TDS desincronizado (ver <see cref="CloseInternalAsync"/>).
    /// </summary>
    internal void MarkDoomed() => _isDoomed = true;

    internal void ClearCurrentTransaction(AseTransaction transaction)
    {
        if (ReferenceEquals(_currentTransaction, transaction)) _currentTransaction = null;
    }

    internal void RaiseInfoMessage(IEnumerable<AseError> errors)
    {
        var list = errors.ToList();
        if (list.Count > 0) InfoMessage?.Invoke(this, new AseInfoMessageEventArgs(new AseErrorCollection(list)));
    }

    /// <summary>
    /// Equivalente a <c>SqlConnection.ClearPool</c> — descarta las conexiones idle del pool de esta
    /// connection string ya mismo (bumpea la generación; las conexiones en uso en este momento se
    /// cierran solas al liberarse, no vuelven al pool). Ver <see cref="Internal.ConnectionPool"/>.
    /// </summary>
    public static void ClearPool(AseConnection connection) =>
        ConnectionPoolManager.Instance.ClearPool(connection.ConnectionString);

    public static void ClearAllPools() => ConnectionPoolManager.Instance.ClearAllPools();

    private void ChangeState(ConnectionState newState)
    {
        if (_state == newState) return;
        var previous = _state;
        _state = newState;
        OnStateChange(new StateChangeEventArgs(previous, newState));
    }

    /// <summary>
    /// Acumula errores del servidor y recién tira al FINAL, después de agotar todo el enumerable —
    /// nunca corta a mitad de camino. Cortar apenas se ve un TdsMessage de error (como hacía la
    /// primera versión de este método) deja sin leer el resto de la respuesta (típicamente el
    /// TDS_DONE que sigue) — bug real encontrado al activar el pooling real en la Fase C: la conexión
    /// volvía al pool con bytes pendientes, y la SIGUIENTE query en reusarla se desincronizaba. Ver
    /// docs/protocol-notes.md.
    /// </summary>
    private static async Task DrainAsync(IAsyncEnumerable<TdsProtocolEvent> events)
    {
        List<AseError>? errors = null;
        await foreach (var evt in events)
        {
            if (evt is TdsMessage { IsError: true } msg)
                (errors ??= new List<AseError>()).Add(new AseError(msg));
        }

        if (errors is not null)
            throw new AseException(new AseErrorCollection(errors));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }
}
