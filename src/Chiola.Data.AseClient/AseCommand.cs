using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Chiola.Data.AseClient.Internal;
using Chiola.Tds;

namespace Chiola.Data.AseClient;

/// <summary>
/// Parametrización "del lado del cliente" — decisión explícita del usuario para esta fase (ver
/// docs/protocol-notes.md): en vez del protocolo RPC binario nativo de TDS (<c>DBRPC</c>/
/// <c>PARAMFMT</c>/<c>PARAMS</c>), cada <c>@parametro</c> se sustituye por su literal SQL (formateado
/// y escapado por <see cref="SqlLiteralFormatter"/>) antes de mandar el texto por <c>TDS_LANGUAGE</c>
/// — el mismo camino ya probado end-to-end en las Fases A3/A4. Para <see cref="CommandType.StoredProcedure"/>
/// con parámetros de salida, se arma <c>EXEC</c> con variables locales <c>OUTPUT</c> y un <c>SELECT</c>
/// final que las devuelve como una fila común, ya que no hay <c>TDS_RETURNVALUE</c> nativo acá.
/// </summary>
public sealed class AseCommand : DbCommand
{
    private static readonly Regex ParameterTokenPattern = new(@"@[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled);

    /// <summary>
    /// Heurístico de texto para <see cref="AseDataReader.GetSchemaTable"/> — primera coincidencia de
    /// <c>FROM &lt;tabla&gt;</c>, sin resolver joins/subqueries. Ver el comentario de
    /// <see cref="AseDataReader.GetSchemaTable"/> sobre por qué no se usa metadata real del wire.
    /// </summary>
    private static readonly Regex FromTablePattern = new(@"\bFROM\s+([A-Za-z_#][A-Za-z0-9_\.\[\]#]*)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private AseConnection? _connection;
    private AseTransaction? _transaction;

    public AseCommand()
    {
    }

    public AseCommand(string commandText)
    {
        CommandText = commandText;
    }

    public AseCommand(string commandText, AseConnection connection)
    {
        CommandText = commandText;
        Connection = connection;
    }

    private string _commandText = string.Empty;

    public override string CommandText
    {
        get => _commandText;
        set => _commandText = value ?? string.Empty;
    }

    public override int CommandTimeout { get; set; } = 30;
    public override CommandType CommandType { get; set; } = CommandType.Text;
    public override bool DesignTimeVisible { get; set; }
    public override UpdateRowSource UpdatedRowSource { get; set; } = UpdateRowSource.None;

    protected override DbConnection? DbConnection
    {
        get => _connection;
        set => _connection = value switch
        {
            null => null,
            AseConnection ase => ase,
            _ => throw new ArgumentException($"Se esperaba un {nameof(AseConnection)}.", nameof(value)),
        };
    }

    public AseConnection? AseConnection
    {
        get => _connection;
        set => _connection = value;
    }

    protected override DbTransaction? DbTransaction
    {
        get => _transaction;
        set => _transaction = value switch
        {
            null => null,
            AseTransaction t => t,
            _ => throw new ArgumentException($"Se esperaba un {nameof(AseTransaction)}.", nameof(value)),
        };
    }

    public new AseParameterCollection Parameters { get; } = new();
    protected override DbParameterCollection DbParameterCollection => Parameters;

    public new AseParameter CreateParameter() => new();
    protected override DbParameter CreateDbParameter() => CreateParameter();

    public override void Cancel()
    {
        // TDS_BUF_ATTN (cancelación real de una query en curso) queda para una fase posterior —
        // no hay nada seguro que hacer acá todavía sin esa primitiva.
    }

    public override void Prepare()
    {
        // Sin RPC nativo no hay un "prepare" real que ganar en esta fase (parametrización por texto).
    }

    public new AseDataReader ExecuteReader() => (AseDataReader)ExecuteDbDataReader(CommandBehavior.Default);
    public new AseDataReader ExecuteReader(CommandBehavior behavior) => (AseDataReader)ExecuteDbDataReader(behavior);

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        // Nota: si el comando es un StoredProcedure con parámetros de salida, el SELECT final que los
        // devuelve queda visible acá como un result set más — la asignación automática a
        // AseParameter.Value (ver ExecuteNonQuery) es específica de ese método en esta fase.
        var connection = RequireConnection();
        var tds = connection.RequireTds();
        var sql = BuildSql(out _);
        var baseTableNameHint = CommandType == CommandType.Text ? FromTablePattern.Match(sql) is { Success: true } m ? m.Groups[1].Value : null : null;

        // CommandBehavior.KeyInfo es lo que DbCommandBuilder pide en el reader "schema-only" que usa
        // para GetSchemaTable() (ver AseDataReader.GetSchemaTable) — ahí, y solo ahí, vale la pena la
        // query adicional de catálogo (síncrona, se drena por completo ANTES del SELECT principal, así
        // que no pisa el ciclo de request/response de la conexión). TDS5 no manda esta info en el
        // ROWFMT del SELECT (a diferencia de SQL Server con FOR BROWSE), así que sin esto
        // AseCommandBuilder no podría generar UPDATE/DELETE contra ninguna tabla real.
        IReadOnlyCollection<string>? keyColumns = null;
        if ((behavior & CommandBehavior.KeyInfo) != 0 && baseTableNameHint is not null)
        {
            try
            {
                keyColumns = ResolvePrimaryKeyColumnsAsync(tds, baseTableNameHint, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch
            {
                // La query de catálogo en sí (no un error de servidor normal — esos vienen como
                // TdsMessage, no como excepción) dejó la conexión en un estado no confiable a mitad de
                // camino. No hay forma segura de seguir con el SELECT principal en la misma conexión —
                // ver docs/protocol-notes.md sobre el contrato de drenaje completo del pool.
                connection.MarkDoomed();
                throw;
            }
        }

        return AseDataReader.CreateAndInitialize(tds.ExecuteAsync(sql), behavior, connection, baseTableNameHint, keyColumns);
    }

    /// <summary>
    /// Resuelve la primary key de <paramref name="tableName"/> consultando el catálogo de sistema de
    /// ASE directamente — <c>sp_pkeys</c>/<c>sp_helpindex</c> (los stored procedures "estándar" de
    /// Sybase/ODBC para esto) resultaron no estar instalados en el ASE de test (devuelven 0 filas
    /// incluso contra una tabla con PK real, confirmado con un dump de bytes), así que no son
    /// confiables como dependencia. En cambio: <c>sysindexes.status</c> tiene el bit <c>0x800</c>
    /// (2048) prendido si y solo si ese índice hace cumplir una PRIMARY KEY (confirmado empíricamente
    /// contrastando 4 combinaciones reales: PK clustered/nonclustered vs. UNIQUE constraint/índice
    /// UNIQUE sin constraint — las cuatro comparten el bit <c>0x02</c> de "unique", pero solo las dos
    /// variantes de PK tienen <c>0x800</c>). <c>INDEX_COL(tabla, indid, N)</c> da el nombre de columna
    /// en la posición N de ese índice sin necesidad de decodificar el empaquetado binario de
    /// <c>sysindexes.keys1/keys2/keys3</c>, y devuelve NULL de forma segura (no error) tanto si no hay
    /// más columnas como si <c>indid</c> es NULL (tabla sin PK) — permite un único SELECT con
    /// <c>UNION ALL</c> de posiciones 1..16 (máximo de columnas por índice en ASE) filtrando los NULL,
    /// en vez de tener que conocer <c>keycnt</c> de antemano.
    ///
    /// Para tablas temporarias (<c>#tabla</c>), <c>sysindexes</c> sin calificar apunta a la base de
    /// datos ACTUAL de la sesión (ej. <c>master</c>), no a <c>tempdb</c> donde vive la metadata real
    /// de la tabla — hay que calificar explícitamente <c>tempdb..sysindexes</c> en ese caso (
    /// <c>OBJECT_ID()</c> e <c>INDEX_COL()</c> sí resuelven <c>#tabla</c> automáticamente sin
    /// calificar, no hizo falta tocarlos).
    /// </summary>
    private static async Task<IReadOnlyCollection<string>> ResolvePrimaryKeyColumnsAsync(TdsConnection tds, string tableName, CancellationToken ct)
    {
        var escaped = tableName.Replace("'", "''");
        var sysindexes = tableName.StartsWith("#", StringComparison.Ordinal) ? "tempdb..sysindexes" : "sysindexes";
        var numbers = string.Join(" UNION ALL ", Enumerable.Range(1, 16).Select(n => $"SELECT {n} AS number"));
        var sql = $@"DECLARE @indid int
SELECT @indid = indid FROM {sysindexes} WHERE id = OBJECT_ID('{escaped}') AND status & 2048 = 2048
SELECT INDEX_COL('{escaped}', @indid, n.number) AS column_name
FROM ({numbers}) n
WHERE INDEX_COL('{escaped}', @indid, n.number) IS NOT NULL";

        var columns = new List<string>();
        var columnNameOrdinal = -1;

        await foreach (var evt in tds.ExecuteAsync(sql, ct).ConfigureAwait(false))
        {
            switch (evt)
            {
                case TdsRowSetStarted rowSet:
                    columnNameOrdinal = -1;
                    for (var i = 0; i < rowSet.Columns.Count; i++)
                    {
                        if (string.Equals(rowSet.Columns[i].Name, "column_name", StringComparison.OrdinalIgnoreCase))
                        {
                            columnNameOrdinal = i;
                            break;
                        }
                    }
                    break;

                case TdsRow row when columnNameOrdinal >= 0 && columnNameOrdinal < row.Values.Length:
                    if (row.Values[columnNameOrdinal] is string name)
                        columns.Add(name);
                    break;
            }
        }

        return columns;
    }

    public override int ExecuteNonQuery()
    {
        var connection = RequireConnection();
        try
        {
            var sql = BuildSql(out var outputParameters);
            if (CommandType == CommandType.StoredProcedure && outputParameters.Count > 0)
                return ExecuteStoredProcedureAndAssignOutputsAsync(sql, outputParameters, CancellationToken.None).GetAwaiter().GetResult();

            var tds = connection.RequireTds();
            return DrainForRecordsAffectedAsync(tds.ExecuteAsync(sql)).GetAwaiter().GetResult();
        }
        catch (AseException)
        {
            throw; // el drenaje ya garantiza que la conexión sigue sana ante un error de servidor normal.
        }
        catch
        {
            // Cualquier otra excepción (IOException, un bug de protocolo, etc.) — no confiar más en
            // esta conexión, que se descarte al cerrarla en vez de volver al pool. Ver docs/protocol-notes.md.
            connection.MarkDoomed();
            throw;
        }
    }

    public override object? ExecuteScalar()
    {
        using var reader = ExecuteReader();
        return reader.Read() && reader.FieldCount > 0 ? reader.GetValue(0) : null;
    }

    /// <summary>
    /// Arma el SQL final a mandar. <paramref name="outputParameters"/> sale vacío salvo para
    /// <see cref="CommandType.StoredProcedure"/> con parámetros de salida/return value — esos los
    /// asigna <see cref="ExecuteStoredProcedureAndAssignOutputsAsync"/>, no este método.
    /// </summary>
    private string BuildSql(out IReadOnlyList<AseParameter> outputParameters)
    {
        if (string.IsNullOrWhiteSpace(CommandText))
            throw new InvalidOperationException("CommandText está vacío.");

        if (CommandType == CommandType.StoredProcedure)
            return BuildStoredProcedureSql(out outputParameters);

        if (CommandType != CommandType.Text)
            throw new NotSupportedException($"CommandType.{CommandType} no soportado.");

        outputParameters = Array.Empty<AseParameter>();
        return SubstituteParameters(CommandText);
    }

    private string SubstituteParameters(string commandText)
    {
        return ParameterTokenPattern.Replace(commandText, match =>
        {
            var name = match.Value;
            if (!TryFindParameter(name, out var parameter))
                return name; // no es uno de nuestros parámetros (ej. una variable local del propio SQL) — se deja igual.

            return SqlLiteralFormatter.Format(parameter.Value, parameter.ResolveEffectiveType());
        });
    }

    private bool TryFindParameter(string nameWithAt, out AseParameter parameter)
    {
        var bare = nameWithAt.TrimStart('@');
        foreach (AseParameter p in Parameters)
        {
            if (string.Equals(p.ParameterName.TrimStart('@'), bare, StringComparison.OrdinalIgnoreCase))
            {
                parameter = p;
                return true;
            }
        }

        parameter = null!;
        return false;
    }

    private string BuildStoredProcedureSql(out IReadOnlyList<AseParameter> outputParameters)
    {
        var procName = CommandText.Trim();
        var callArgs = new List<string>();
        var declares = new List<string>();
        var selects = new List<string>();
        var outputs = new List<AseParameter>();

        foreach (AseParameter p in Parameters)
        {
            var paramRef = p.ParameterName.StartsWith("@", StringComparison.Ordinal) ? p.ParameterName : "@" + p.ParameterName;

            if (p.Direction is ParameterDirection.Output or ParameterDirection.InputOutput)
            {
                var localVar = "@__out_" + paramRef.TrimStart('@');
                declares.Add($"DECLARE {localVar} {SqlTypeName(p)}");
                if (p.Direction == ParameterDirection.InputOutput)
                    declares.Add($"SELECT {localVar} = {SqlLiteralFormatter.Format(p.Value, p.ResolveEffectiveType())}");
                callArgs.Add($"{paramRef} = {localVar} OUTPUT");
                selects.Add(localVar);
                outputs.Add(p);
            }
            else if (p.Direction == ParameterDirection.ReturnValue)
            {
                declares.Add("DECLARE @__retval int");
                selects.Insert(0, "@__retval"); // el return value va primero, por convención
                outputs.Insert(0, p);
            }
            else
            {
                callArgs.Add($"{paramRef} = {SqlLiteralFormatter.Format(p.Value, p.ResolveEffectiveType())}");
            }
        }

        var hasReturnValue = outputs.Count > 0 && outputs[0].Direction == ParameterDirection.ReturnValue;
        var execPrefix = hasReturnValue ? "EXEC @__retval = " : "EXEC ";

        var sb = new StringBuilder();
        foreach (var d in declares) sb.AppendLine(d);
        sb.Append(execPrefix).Append(procName);
        if (callArgs.Count > 0) sb.Append(' ').Append(string.Join(", ", callArgs));
        if (selects.Count > 0) sb.AppendLine().Append("SELECT ").Append(string.Join(", ", selects));

        outputParameters = outputs;
        return sb.ToString();
    }

    private static string SqlTypeName(AseParameter p) => p.AseDbType switch
    {
        AseDbType.Bit => "bit",
        AseDbType.TinyInt => "tinyint",
        AseDbType.SmallInt => "smallint",
        AseDbType.Int => "int",
        AseDbType.BigInt => "decimal(20,0)", // ver protocol-notes.md — ASE representa bigint así en el wire
        AseDbType.Real => "real",
        AseDbType.Float => "float",
        AseDbType.Money => "money",
        AseDbType.SmallMoney => "smallmoney",
        AseDbType.DateTime => "datetime",
        AseDbType.SmallDateTime => "smalldatetime",
        AseDbType.Char => $"char({Math.Max(p.Size, 1)})",
        AseDbType.VarChar or AseDbType.Text => $"varchar({(p.Size > 0 ? p.Size : 8000)})",
        AseDbType.Binary => $"binary({Math.Max(p.Size, 1)})",
        AseDbType.VarBinary or AseDbType.Image or AseDbType.Guid => $"varbinary({(p.Size > 0 ? p.Size : 8000)})",
        AseDbType.Decimal or AseDbType.Numeric => $"decimal({(p.Precision > 0 ? p.Precision : 18)},{p.Scale})",
        _ => "varchar(8000)",
    };

    /// <summary>Ejecuta el batch armado por <see cref="BuildStoredProcedureSql"/> y asigna los valores de salida leídos del SELECT final.</summary>
    private async Task<int> ExecuteStoredProcedureAndAssignOutputsAsync(string sql, IReadOnlyList<AseParameter> outputParameters, CancellationToken ct)
    {
        var recordsAffected = 0;
        object?[]? lastRow = null;
        List<AseError>? errors = null;

        await foreach (var evt in RequireConnection().RequireTds().ExecuteAsync(sql, ct))
        {
            switch (evt)
            {
                case TdsRow row: lastRow = row.Values; break;
                case TdsDone done: recordsAffected = done.RowCount; break;
                // Se acumula, no se tira todavía — ver el comentario de DrainForRecordsAffectedAsync.
                case TdsMessage { IsError: true } msg: (errors ??= new List<AseError>()).Add(new AseError(msg)); break;
            }
        }

        if (errors is not null)
            throw new AseException(new AseErrorCollection(errors));

        if (lastRow is not null)
        {
            for (var i = 0; i < outputParameters.Count && i < lastRow.Length; i++)
                outputParameters[i].Value = lastRow[i] ?? DBNull.Value;
        }

        return recordsAffected;
    }

    /// <summary>
    /// Acumula errores y recién tira al final, después de agotar el <c>await foreach</c> — cortar
    /// apenas se ve un error (como hacía la primera versión) deja sin leer el resto de la respuesta
    /// (el TDS_DONE que sigue), desincronizando la conexión para la próxima vez que se reuse desde el
    /// pool. Bug real encontrado al activar el pooling real en la Fase C — ver docs/protocol-notes.md.
    /// </summary>
    private async Task<int> DrainForRecordsAffectedAsync(IAsyncEnumerable<TdsProtocolEvent> events)
    {
        var total = 0;
        var sawAny = false;
        List<AseError>? errors = null;

        await foreach (var evt in events)
        {
            switch (evt)
            {
                case TdsDone done: total += done.RowCount; sawAny = true; break;
                case TdsMessage { IsError: true } msg: (errors ??= new List<AseError>()).Add(new AseError(msg)); break;
            }
        }

        if (errors is not null)
            throw new AseException(new AseErrorCollection(errors));

        return sawAny ? total : -1;
    }

    private AseConnection RequireConnection() =>
        _connection ?? throw new InvalidOperationException("AseCommand.Connection no está seteado.");

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
    }
}
