using System.Collections;
using System.Data;
using System.Data.Common;
using System.Linq;
using Chiola.Tds;

namespace Chiola.Data.AseClient;

public sealed class AseDataReader : DbDataReader
{
    private readonly IAsyncEnumerator<TdsProtocolEvent> _events;
    private readonly CommandBehavior _behavior;
    private readonly AseConnection? _owner;
    private readonly string? _baseTableNameHint;
    private readonly IReadOnlyCollection<string> _keyColumns;
    private IReadOnlyList<TdsColumnInfo> _columns = Array.Empty<TdsColumnInfo>();
    private object?[] _currentRow = Array.Empty<object?>();
    private bool _hasCurrentRow;
    private bool _isClosed;
    private bool _hasRows;
    private int _recordsAffected = -1;
    private bool _pendingRowSet; // true si ya se vio el próximo TdsRowSetStarted pero no se consumió con NextResult()
    private IReadOnlyList<TdsColumnInfo> _pendingColumns = Array.Empty<TdsColumnInfo>();
    private List<AseError>? _pendingErrors;

    internal AseDataReader(IAsyncEnumerable<TdsProtocolEvent> events, CommandBehavior behavior, AseConnection? owner, string? baseTableNameHint = null, IReadOnlyCollection<string>? keyColumns = null)
    {
        _behavior = behavior;
        _owner = owner;
        _baseTableNameHint = baseTableNameHint;
        _keyColumns = keyColumns ?? Array.Empty<string>();
        _events = events.GetAsyncEnumerator();
    }

    internal static AseDataReader CreateAndInitialize(IAsyncEnumerable<TdsProtocolEvent> events, CommandBehavior behavior, AseConnection? owner, string? baseTableNameHint = null, IReadOnlyCollection<string>? keyColumns = null)
    {
        var reader = new AseDataReader(events, behavior, owner, baseTableNameHint, keyColumns);
        try
        {
            reader.InitializeAsync().GetAwaiter().GetResult();
            return reader;
        }
        catch
        {
            // Si Initialize() tira (ej. AseException por un error del servidor), el caller nunca
            // recibe esta instancia — nadie va a llamar Close()/Dispose() sobre ella. Hay que drenar y
            // liberar el enumerador ACÁ, si no el TdsConnection subyacente queda con bytes sin leer la
            // próxima vez que se reusa desde el pool. Ver docs/protocol-notes.md.
            reader.CloseInternalAsync().GetAwaiter().GetResult();
            throw;
        }
    }

    internal async Task InitializeAsync(CancellationToken ct = default)
    {
        await AdvanceToNextRowSetAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Avanza hasta encontrar un nuevo result set (o el final del batch). Usado por el constructor y por <see cref="NextResult"/>.</summary>
    private async Task<bool> AdvanceToNextRowSetAsync(CancellationToken ct)
    {
        if (_pendingRowSet)
        {
            _pendingRowSet = false;
            _columns = _pendingColumns;
            _hasRows = false;
            _hasCurrentRow = false;
            return true;
        }

        while (await _events.MoveNextAsync().ConfigureAwait(false))
        {
            switch (_events.Current)
            {
                case TdsRowSetStarted rowSet:
                    _columns = rowSet.Columns;
                    _hasRows = false;
                    _hasCurrentRow = false;
                    return true;

                case TdsMessage { IsError: true } errorMsg:
                    // Se acumula, NO se tira todavía — cortar acá dejaría sin leer el resto de la
                    // respuesta (típicamente el TDS_DONE que sigue), desincronizando la conexión para
                    // la PRÓXIMA vez que se reuse desde el pool. Bug real encontrado al activar el
                    // pooling real en la Fase C — ver docs/protocol-notes.md.
                    (_pendingErrors ??= new List<AseError>()).Add(new AseError(errorMsg));
                    break;

                case TdsDone done:
                    // OJO: no cortar acá en base a done.MoreResults — confirmado empíricamente (igual
                    // que en TdsConnection.ExecuteAsync, ver docs/protocol-notes.md) que ese bit no es
                    // confiable como señal de "quedan más statements en este batch". Un batch con un
                    // DECLARE/SELECT de asignación (sin filas) ANTES del SELECT real puede reportar
                    // MoreResults=false en el DONE de esa sentencia intermedia — cortar acá dejaba a
                    // AdvanceToNextRowSetAsync sin encontrar nunca el result set real que sigue. La
                    // única señal confiable de "no queda nada más" es que el enumerable subyacente se
                    // agote (MoveNextAsync devuelve false), que es lo que ya maneja el while de más
                    // abajo. Bug real encontrado al reemplazar sp_pkeys por una query de catálogo
                    // multi-sentencia (Fase D) — antes nunca se había ejercitado este camino vía
                    // AseDataReader (los DECLARE+EXEC+SELECT de stored procedures se leen directo desde
                    // TdsConnection, no pasan por acá).
                    _recordsAffected = done.RowCount;
                    break;
            }
        }

        ThrowIfPendingErrors();
        return false;
    }

    public override bool Read()
    {
        ThrowIfClosed();

        while (_events.MoveNextAsync().AsTask().GetAwaiter().GetResult())
        {
            switch (_events.Current)
            {
                case TdsRow row:
                    _currentRow = row.Values;
                    _hasCurrentRow = true;
                    _hasRows = true;
                    return true;

                case TdsMessage { IsError: true } errorMsg:
                    (_pendingErrors ??= new List<AseError>()).Add(new AseError(errorMsg));
                    break;

                case TdsDone done:
                    _recordsAffected = done.RowCount;
                    _hasCurrentRow = false;
                    ThrowIfPendingErrors();
                    return false;

                case TdsRowSetStarted nextRowSet:
                    // Un result set nuevo empezó antes de que se pidiera NextResult() — se guarda para esa llamada.
                    _pendingRowSet = true;
                    _pendingColumns = nextRowSet.Columns;
                    _hasCurrentRow = false;
                    ThrowIfPendingErrors();
                    return false;
            }
        }

        _hasCurrentRow = false;
        ThrowIfPendingErrors();
        return false;
    }

    private void ThrowIfPendingErrors()
    {
        if (_pendingErrors is null) return;
        var errors = _pendingErrors;
        _pendingErrors = null;
        throw new AseException(new AseErrorCollection(errors));
    }

    public override bool NextResult()
    {
        ThrowIfClosed();
        return AdvanceToNextRowSetAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public override int Depth => 0;
    public override int FieldCount => _columns.Count;
    public override bool HasRows => _hasRows;
    public override bool IsClosed => _isClosed;
    public override int RecordsAffected => _recordsAffected;
    public override object this[int ordinal] => GetValue(ordinal);
    public override object this[string name] => GetValue(GetOrdinal(name));

    public override string GetName(int ordinal) => _columns[ordinal].Name;

    public override int GetOrdinal(string name)
    {
        for (var i = 0; i < _columns.Count; i++)
        {
            if (string.Equals(_columns[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
        }

        throw new IndexOutOfRangeException($"No existe la columna '{name}'.");
    }

    public override Type GetFieldType(int ordinal) => _columns[ordinal].ClrType;
    public override string GetDataTypeName(int ordinal) => _columns[ordinal].ClrType.Name;

    public override object GetValue(int ordinal) => RequireRow()[ordinal] ?? DBNull.Value;

    public override int GetValues(object[] values)
    {
        var row = RequireRow();
        var count = Math.Min(values.Length, row.Length);
        for (var i = 0; i < count; i++) values[i] = row[i] ?? DBNull.Value;
        return count;
    }

    public override bool IsDBNull(int ordinal) => RequireRow()[ordinal] is null;

    public override bool GetBoolean(int ordinal) => (bool)RequireValue(ordinal);
    public override byte GetByte(int ordinal) => (byte)RequireValue(ordinal);
    public override short GetInt16(int ordinal) => (short)RequireValue(ordinal);
    public override int GetInt32(int ordinal) => (int)RequireValue(ordinal);
    public override long GetInt64(int ordinal) => Convert.ToInt64(RequireValue(ordinal));
    public override float GetFloat(int ordinal) => (float)RequireValue(ordinal);
    public override double GetDouble(int ordinal) => Convert.ToDouble(RequireValue(ordinal));
    public override decimal GetDecimal(int ordinal) => Convert.ToDecimal(RequireValue(ordinal));
    public override DateTime GetDateTime(int ordinal) => (DateTime)RequireValue(ordinal);
    public override string GetString(int ordinal) => (string)RequireValue(ordinal);
    public override char GetChar(int ordinal) => ((string)RequireValue(ordinal))[0];

    /// <summary>
    /// Solo funciona si la columna es <c>binary(16)</c> (mapea explícitamente a Guid) o el valor ya
    /// es un <see cref="Guid"/> — nunca automático para cualquier <c>binary</c>/<c>varbinary</c> de
    /// otro ancho. Pedirlo acá ES el pedido explícito (ver docs/protocol-notes.md, mapeo de GUID).
    /// </summary>
    public override Guid GetGuid(int ordinal)
    {
        var value = RequireValue(ordinal);
        if (value is Guid guid) return guid;
        if (value is byte[] { Length: 16 } bytes) return new Guid(bytes);
        throw new InvalidCastException($"La columna {ordinal} no se puede leer como Guid (tipo real: {value.GetType()}).");
    }

    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
    {
        var bytes = (byte[])RequireValue(ordinal);
        if (buffer is null) return bytes.Length;

        var toCopy = (int)Math.Min(length, bytes.Length - dataOffset);
        if (toCopy <= 0) return 0;
        Array.Copy(bytes, dataOffset, buffer, bufferOffset, toCopy);
        return toCopy;
    }

    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
    {
        var s = (string)RequireValue(ordinal);
        if (buffer is null) return s.Length;

        var toCopy = (int)Math.Min(length, s.Length - dataOffset);
        if (toCopy <= 0) return 0;
        s.CopyTo((int)dataOffset, buffer, bufferOffset, toCopy);
        return toCopy;
    }

    public override IEnumerator GetEnumerator() => new DbEnumerator(this, closeReader: false);

    /// <summary>
    /// Necesario para que <see cref="AseCommandBuilder"/> pueda generar INSERT/UPDATE/DELETE — la
    /// implementación base de <see cref="DbDataReader.GetSchemaTable"/> tira NotSupportedException
    /// si no se overridea, y <see cref="System.Data.Common.DbCommandBuilder"/> depende de esto para
    /// leer nombre/tipo de columna. Bug real encontrado al probar el ciclo completo Fill→Update
    /// contra una tabla real (Fase D) — ver docs/protocol-notes.md.
    ///
    /// <see cref="SchemaTableColumn.BaseTableName"/> sale de <see cref="_baseTableNameHint"/> — un
    /// heurístico de texto (primera coincidencia de <c>FROM &lt;tabla&gt;</c> en el SQL, ver
    /// <see cref="AseCommand"/>), NO de metadata real del wire: TDS5 solo manda <c>TDS_TABNAME</c>
    /// en "modo browse" (requiere negociación de capacidad adicional y una sentencia con
    /// <c>FOR BROWSE</c>), fuera de alcance de esta fase. Misma limitación estructural que
    /// <see cref="System.Data.Common.DbCommandBuilder"/> ya tiene documentada: solo sirve para un
    /// SELECT de una sola tabla, sin joins.
    /// </summary>
    public override DataTable GetSchemaTable()
    {
        var table = new DataTable("SchemaTable");
        table.Columns.Add(SchemaTableColumn.ColumnName, typeof(string));
        table.Columns.Add(SchemaTableColumn.ColumnOrdinal, typeof(int));
        table.Columns.Add(SchemaTableColumn.ColumnSize, typeof(int));
        table.Columns.Add(SchemaTableColumn.NumericPrecision, typeof(short));
        table.Columns.Add(SchemaTableColumn.NumericScale, typeof(short));
        table.Columns.Add(SchemaTableColumn.DataType, typeof(Type));
        table.Columns.Add(SchemaTableColumn.ProviderType, typeof(AseDbType));
        table.Columns.Add(SchemaTableColumn.IsLong, typeof(bool));
        table.Columns.Add(SchemaTableColumn.AllowDBNull, typeof(bool));
        table.Columns.Add(SchemaTableColumn.IsUnique, typeof(bool));
        table.Columns.Add(SchemaTableColumn.IsKey, typeof(bool));
        table.Columns.Add(SchemaTableColumn.BaseSchemaName, typeof(string));
        table.Columns.Add(SchemaTableOptionalColumn.BaseCatalogName, typeof(string));
        table.Columns.Add(SchemaTableColumn.BaseTableName, typeof(string));
        table.Columns.Add(SchemaTableColumn.BaseColumnName, typeof(string));
        table.Columns.Add(SchemaTableOptionalColumn.IsAutoIncrement, typeof(bool));
        table.Columns.Add(SchemaTableOptionalColumn.IsReadOnly, typeof(bool));
        table.Columns.Add(SchemaTableOptionalColumn.IsRowVersion, typeof(bool));
        table.Columns.Add(SchemaTableOptionalColumn.IsHidden, typeof(bool));

        for (var i = 0; i < _columns.Count; i++)
        {
            var column = _columns[i];
            var row = table.NewRow();
            row[SchemaTableColumn.ColumnName] = column.Name;
            row[SchemaTableColumn.ColumnOrdinal] = i;
            row[SchemaTableColumn.ColumnSize] = -1;
            row[SchemaTableColumn.NumericPrecision] = (short)column.Precision;
            row[SchemaTableColumn.NumericScale] = (short)column.Scale;
            row[SchemaTableColumn.DataType] = column.ClrType;
            row[SchemaTableColumn.ProviderType] = MapToAseDbType(column.ClrType);
            row[SchemaTableColumn.IsLong] = false;
            row[SchemaTableColumn.AllowDBNull] = true;
            var isKey = _keyColumns.Contains(column.Name, StringComparer.OrdinalIgnoreCase);
            row[SchemaTableColumn.IsUnique] = isKey;
            row[SchemaTableColumn.IsKey] = isKey;
            row[SchemaTableColumn.BaseSchemaName] = DBNull.Value;
            row[SchemaTableOptionalColumn.BaseCatalogName] = DBNull.Value;
            row[SchemaTableColumn.BaseTableName] = _baseTableNameHint ?? string.Empty;
            row[SchemaTableColumn.BaseColumnName] = column.Name;
            row[SchemaTableOptionalColumn.IsAutoIncrement] = false;
            row[SchemaTableOptionalColumn.IsReadOnly] = false;
            row[SchemaTableOptionalColumn.IsRowVersion] = false;
            row[SchemaTableOptionalColumn.IsHidden] = false;
            table.Rows.Add(row);
        }

        return table;
    }

    private static AseDbType MapToAseDbType(Type clrType)
    {
        if (clrType == typeof(bool)) return AseDbType.Bit;
        if (clrType == typeof(byte)) return AseDbType.TinyInt;
        if (clrType == typeof(short)) return AseDbType.SmallInt;
        if (clrType == typeof(int)) return AseDbType.Int;
        if (clrType == typeof(long)) return AseDbType.BigInt;
        if (clrType == typeof(float)) return AseDbType.Real;
        if (clrType == typeof(double)) return AseDbType.Float;
        if (clrType == typeof(decimal)) return AseDbType.Decimal;
        if (clrType == typeof(DateTime)) return AseDbType.DateTime;
        if (clrType == typeof(byte[])) return AseDbType.VarBinary;
        return AseDbType.VarChar;
    }

    public override void Close() => CloseInternalAsync().GetAwaiter().GetResult();

    private async Task CloseInternalAsync()
    {
        if (_isClosed) return;
        _isClosed = true;

        try
        {
            // Drenar lo que quede sin leer — si el caller no leyó todas las filas/result sets (ej.
            // ExecuteScalar corta después de la primera fila), el TdsConnection subyacente quedaría
            // con bytes pendientes, que corromperían la PRÓXIMA vez que esta conexión se reuse desde
            // el pool. Bug real encontrado al activar el pooling real en la Fase C — ver
            // docs/protocol-notes.md. Cualquier error de servidor que aparezca acá ya no importa (el
            // caller decidió no seguir leyendo), así que se descarta a propósito.
            while (await _events.MoveNextAsync().ConfigureAwait(false))
            {
            }
        }
        catch
        {
            // Si drenar en sí tira (ej. un desync real, no un simple error de servidor ya reportado),
            // no hay mucho más que hacer acá salvo asegurar que igual se marque la conexión como
            // sospechosa — ver el catch de más abajo.
            _owner?.MarkDoomed();
        }
        finally
        {
            try
            {
                await _events.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                _owner?.MarkDoomed();
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Close();
        base.Dispose(disposing);
    }

    private object?[] RequireRow()
    {
        if (!_hasCurrentRow) throw new InvalidOperationException("No hay una fila actual — llamá Read() primero.");
        return _currentRow;
    }

    private object RequireValue(int ordinal)
    {
        var value = RequireRow()[ordinal];
        if (value is null) throw new InvalidCastException($"La columna {ordinal} es NULL.");
        return value;
    }

    private void ThrowIfClosed()
    {
        if (_isClosed) throw new InvalidOperationException("El AseDataReader ya está cerrado.");
    }
}
