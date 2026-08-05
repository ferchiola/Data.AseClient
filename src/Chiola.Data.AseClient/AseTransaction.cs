using System.Data;
using System.Data.Common;

namespace Chiola.Data.AseClient;

public sealed class AseTransaction : DbTransaction
{
    private readonly AseConnection _connection;
    private bool _completed;

    internal AseTransaction(AseConnection connection, IsolationLevel isolationLevel)
    {
        _connection = connection;
        IsolationLevel = isolationLevel == IsolationLevel.Unspecified ? IsolationLevel.ReadCommitted : isolationLevel;
    }

    public override IsolationLevel IsolationLevel { get; }
    protected override DbConnection DbConnection => _connection;

    /// <summary>True una vez que se hizo commit o rollback — una transacción completada no necesita rollback en Dispose.</summary>
    internal bool IsCompleted => _completed;

    internal void BeginInternal()
    {
        var isolationSql = IsolationLevel switch
        {
            IsolationLevel.ReadUncommitted => "SET TRANSACTION ISOLATION LEVEL 0",
            IsolationLevel.ReadCommitted => "SET TRANSACTION ISOLATION LEVEL 1",
            IsolationLevel.RepeatableRead => "SET TRANSACTION ISOLATION LEVEL 2",
            IsolationLevel.Serializable => "SET TRANSACTION ISOLATION LEVEL 3",
            _ => null,
        };

        var tds = _connection.RequireTds();
        if (isolationSql is not null)
            DrainAsync(tds.ExecuteAsync(isolationSql)).GetAwaiter().GetResult();
        DrainAsync(tds.ExecuteAsync("BEGIN TRANSACTION")).GetAwaiter().GetResult();
    }

    public override void Commit()
    {
        if (_completed) throw new InvalidOperationException("La transacción ya fue confirmada o revertida.");
        DrainAsync(_connection.RequireTds().ExecuteAsync("COMMIT TRANSACTION")).GetAwaiter().GetResult();
        Complete();
    }

    public override void Rollback()
    {
        if (_completed) throw new InvalidOperationException("La transacción ya fue confirmada o revertida.");
        DrainAsync(_connection.RequireTds().ExecuteAsync("ROLLBACK TRANSACTION")).GetAwaiter().GetResult();
        Complete();
    }

    /// <summary>Usado por <see cref="AseConnection"/> al cerrar/disponer con una transacción sin confirmar — best-effort, nunca lanza.</summary>
    internal async Task RollbackSilentlyAsync()
    {
        if (_completed) return;
        try
        {
            var tds = _connection.RequireTdsOrNull();
            if (tds is not null)
                await DrainAsync(tds.ExecuteAsync("ROLLBACK TRANSACTION")).ConfigureAwait(false);
        }
        catch
        {
            // best-effort — la conexión puede estar rota; el rollback implícito del servidor al cortar la sesión alcanza.
        }
        finally
        {
            _completed = true;
        }
    }

    private void Complete()
    {
        _completed = true;
        _connection.ClearCurrentTransaction(this);
    }

    /// <summary>Ver el comentario equivalente en <c>AseConnection.DrainAsync</c> — nunca corta antes de agotar el enumerable.</summary>
    private static async Task DrainAsync(IAsyncEnumerable<Chiola.Tds.TdsProtocolEvent> events)
    {
        List<AseError>? errors = null;
        await foreach (var evt in events)
        {
            if (evt is Chiola.Tds.TdsMessage { IsError: true } msg)
                (errors ??= new List<AseError>()).Add(new AseError(msg));
        }

        if (errors is not null)
            throw new AseException(new AseErrorCollection(errors));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_completed)
        {
            // DbTransaction.Dispose() "abandona" la transacción sin confirmar — hacemos rollback
            // explícito para no dejarla colgada del lado del servidor (mismo criterio que el
            // rollback-antes-de-logout de AseConnection).
            RollbackSilentlyAsync().GetAwaiter().GetResult();
        }

        base.Dispose(disposing);
    }
}
