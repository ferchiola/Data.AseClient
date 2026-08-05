using System.Runtime.CompilerServices;
using System.Text;
using Chiola.Tds.Network;
using Chiola.Tds.Protocol;
using Chiola.Tds.Protocol.Charset;
using Chiola.Tds.Protocol.DataTypes;
using Chiola.Tds.Protocol.Framing;
using Chiola.Tds.Protocol.Login;
using Chiola.Tds.Protocol.Tokens;

namespace Chiola.Tds;

/// <summary>
/// Conexión TDS a nivel protocolo. Login/logout, resolución de charset (Fase A2) y ciclo de query
/// básico (Fase A3: <see cref="ExecuteAsync"/>). RPC/parámetros de salida y la matriz completa de
/// tipos llegan en la Fase A4.
/// </summary>
public sealed class TdsConnection : IAsyncDisposable
{
    private readonly TdsSocket _socket;
    private readonly TdsPacketReader _reader;
    private readonly TdsConnectionOptions _options;
    private bool _loggedOut;

    private TdsConnection(TdsSocket socket, TdsPacketReader reader, TdsConnectionOptions options, Encoding resolvedCharset, string serverName, string database)
    {
        _socket = socket;
        _reader = reader;
        _options = options;
        ResolvedCharset = resolvedCharset;
        ServerName = serverName;
        Database = database;
    }

    public Encoding ResolvedCharset { get; }

    /// <summary>Nombre de producto del servidor reportado en el LOGINACK (ej. "ASE").</summary>
    public string ServerName { get; }

    /// <summary>
    /// Base de datos actual — se actualiza con cada <c>TDS_ENVCHANGE</c> de tipo database que reporte
    /// el servidor (incluido el del login, y cualquier <c>USE</c>/cambio implícito durante una query).
    /// </summary>
    public string Database { get; private set; }

    public static async Task<TdsConnection> ConnectAsync(TdsConnectionOptions options, CancellationToken ct = default)
    {
        CharsetMap.EnsureCodePagesProviderRegistered();

        var socket = await TdsSocket.ConnectAsync(options.Host, options.Port, options.ConnectTimeout, ct).ConfigureAwait(false);
        try
        {
            await LoginRequest.SendAsync(socket.Stream, options, ct).ConfigureAwait(false);

            var reader = new TdsPacketReader(socket.Stream);

            // Durante el login todavía no hay charset confirmado por el servidor — los textos que
            // manda en esta etapa (nombre de servidor, mensajes de error) son ASCII-safe en la práctica.
            var loginEncoding = Encoding.ASCII;

            LoginAckToken? loginAck = null;
            string? resolvedCharsetName = options.Charset;

            // OJO: se siembra vacío, NO con options.Database — el login TDS5 no tiene un campo real
            // de "database" (ver docs/protocol-notes.md), así que pedir una base inexistente no la
            // "solicita" en ningún lado del paquete de login; ASE simplemente loguea con la default
            // real del usuario y NO manda ENVCHANGE si esa default coincide con lo pedido. Sembrar
            // esto con options.Database hacía que Database quedara reportando la base PEDIDA aunque
            // el servidor nunca la haya confirmado — bug real que dejaba pasar un Open() contra una
            // base inexistente sin ningún error (ver AseConnection.OpenAsync, Fase B).
            var database = string.Empty;
            var errors = new List<EedToken>();
            var done = false;

            while (!done)
            {
                if (!await reader.HasMoreDataAsync(ct).ConfigureAwait(false))
                    throw new TdsLoginException("El servidor cerró la conexión durante el login sin enviar un TDS_DONE.");

                var tokenByte = await reader.ReadByteAsync(ct).ConfigureAwait(false);
                switch ((TokenType)tokenByte)
                {
                    case TokenType.LoginAck:
                        loginAck = await LoginAckToken.ReadAsync(reader, loginEncoding, ct).ConfigureAwait(false);
                        break;

                    case TokenType.EnvChange:
                        var envChange = await EnvironmentChangeToken.ReadAsync(reader, loginEncoding, ct).ConfigureAwait(false);
                        if (envChange.EnvironmentType == EnvironmentChangeType.Charset)
                            resolvedCharsetName = envChange.NewValue;
                        else if (envChange.EnvironmentType == EnvironmentChangeType.Database)
                            database = envChange.NewValue;
                        break;

                    case TokenType.Eed:
                        var eed = await EedToken.ReadAsync(reader, loginEncoding, ct).ConfigureAwait(false);
                        if (eed.IsError) errors.Add(eed);
                        break;

                    case TokenType.Done:
                    case TokenType.DoneProc:
                    case TokenType.DoneInProc:
                        await DoneToken.ReadAsync(reader, ct).ConfigureAwait(false);
                        done = true;
                        break;

                    default:
                        // El dispatcher genérico "nunca crashear ante token desconocido" llega en la
                        // Fase A3 (necesita conocer la longitud autodeclarada de cada token para poder
                        // saltarlo con seguridad). Durante el login, un token no reconocido acá sería
                        // un problema real de nuestro propio layout, no algo a tolerar en silencio.
                        throw new TdsLoginException(
                            $"Token TDS inesperado (0x{tokenByte:X2}) durante el login.");
                }
            }

            if (errors.Count > 0)
                throw new TdsLoginException(string.Join("; ", errors.ConvertAll(e => $"[{e.MsgNumber}] {e.Message}")));

            if (loginAck is null || !loginAck.Success)
                throw new TdsLoginException("El servidor rechazó el login (no llegó un TDS_LOGINACK exitoso).");

            var encoding = CharsetMap.Resolve(resolvedCharsetName);
            var connection = new TdsConnection(socket, reader, options, encoding, loginAck.ServerName, database);
            options.Logger?.Debug($"Login exitoso contra '{loginAck.ServerName}' ({options.Host}:{options.Port}), charset resuelto '{encoding.WebName}'.");

            // ENVCHANGE de database resultó no ser confiable como fuente de verdad (ver
            // docs/protocol-notes.md): ASE no lo manda si la base ya es la default del login, ni
            // siquiera con un USE explícito al mismo nombre — solo con una transición real detectada
            // internamente, que no podemos predecir de antemano. SELECT DB_NAME() es la única forma
            // confiable de saber la base actual.
            await connection.RefreshDatabaseAsync(ct).ConfigureAwait(false);

            return connection;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Actualiza <see cref="Database"/> consultando <c>SELECT DB_NAME()</c> directamente — la única
    /// forma confiable de saberlo (ver comentario en <see cref="ConnectAsync"/>). Se llama una vez
    /// después del login, y de nuevo después de cualquier <c>USE</c> explícito que un consumidor
    /// mande (ej. <c>AseConnection.OpenAsync</c> cuando el connection string pide una base distinta).
    /// </summary>
    public async Task RefreshDatabaseAsync(CancellationToken ct = default)
    {
        await foreach (var evt in ExecuteAsync("SELECT DB_NAME()", ct).ConfigureAwait(false))
        {
            if (evt is TdsRow { Values.Length: > 0 } row && row.Values[0] is string dbName)
                Database = dbName;
        }
    }

    /// <summary>
    /// Ejecuta SQL crudo (buffer TDS_LANGUAGE) y va emitiendo eventos a medida que llegan —
    /// <see cref="TdsRowSetStarted"/> una vez por result set, <see cref="TdsRow"/> por cada fila (ya
    /// convertida a tipos CLR), <see cref="TdsMessage"/> por cada mensaje/error del servidor, y
    /// <see cref="TdsDone"/> al terminar. Tokens no reconocidos se saltan y se loguean (nunca
    /// crashea) — ver <see cref="Protocol.Tokens.CatchAllToken"/>.
    /// </summary>
    public async IAsyncEnumerable<TdsProtocolEvent> ExecuteAsync(string sqlText, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await LanguagePacket.SendAsync(_socket.Stream, sqlText, ResolvedCharset, _options.PacketSize, ct).ConfigureAwait(false);
        _reader.BeginNewMessage();

        IReadOnlyList<ColumnFormat>? currentColumns = null;

        while (true)
        {
            if (!await _reader.HasMoreDataAsync(ct).ConfigureAwait(false))
                yield break;

            var tokenByte = await _reader.ReadByteAsync(ct).ConfigureAwait(false);
            switch ((TokenType)tokenByte)
            {
                case TokenType.RowFormat:
                    var format = await RowFormatToken.ReadAsync(_reader, ResolvedCharset, ct).ConfigureAwait(false);
                    currentColumns = format.Columns;
                    yield return new TdsRowSetStarted(format.Columns.Select(MapColumnInfo).ToList());
                    break;

                case TokenType.Control:
                    await ControlToken.SkipAsync(_reader, ct).ConfigureAwait(false);
                    break;

                case TokenType.EnvChange:
                    var envChange = await EnvironmentChangeToken.ReadAsync(_reader, ResolvedCharset, ct).ConfigureAwait(false);
                    if (envChange.EnvironmentType == EnvironmentChangeType.Database)
                        Database = envChange.NewValue;
                    break;

                case TokenType.Row:
                    if (currentColumns is null)
                        throw new InvalidOperationException("Llegó un TDS_ROW sin un TDS_ROWFMT previo.");
                    var values = await RowToken.ReadAsync(_reader, currentColumns, ResolvedCharset, ct).ConfigureAwait(false);
                    yield return new TdsRow(values);
                    break;

                case TokenType.Eed:
                    var eed = await EedToken.ReadAsync(_reader, ResolvedCharset, ct).ConfigureAwait(false);
                    if (eed.IsError) _options.Logger?.Error($"[{eed.MsgNumber}] {eed.Message}");
                    else _options.Logger?.Trace($"[{eed.MsgNumber}] {eed.Message}");
                    yield return new TdsMessage(eed.IsError, eed.MsgNumber, eed.Severity, eed.Message);
                    break;

                case TokenType.ReturnStatus:
                    var returnStatus = await ReturnStatusToken.ReadAsync(_reader, ct).ConfigureAwait(false);
                    yield return new TdsReturnStatus(returnStatus);
                    break;

                case TokenType.Done:
                case TokenType.DoneProc:
                case TokenType.DoneInProc:
                    // OJO: no usar done.MoreResults para decidir si seguir leyendo del socket —
                    // confirmado empíricamente que ese bit puede venir en 1 para sentencias simples de
                    // una sola respuesta (ej. "BEGIN TRANSACTION") sin que eso signifique que el
                    // servidor va a mandar más bytes en este intercambio. Tratarlo como señal de "seguir
                    // leyendo" causaba un deadlock real: FillBufferAsync se quedaba esperando para
                    // siempre un paquete que el servidor nunca manda hasta la próxima request del
                    // cliente. HasMoreDataAsync() en el tope del loop ya es la autoridad correcta sobre
                    // si queda más para leer — MoreResults se expone igual en el evento por si le
                    // sirve de información al consumidor, pero no controla el loop.
                    var done = await DoneToken.ReadAsync(_reader, ct).ConfigureAwait(false);
                    yield return new TdsDone(done.RowCount, done.MoreResults);
                    break;

                default:
                    await CatchAllToken.SkipAsync(_reader, tokenByte, _options.Logger, ct).ConfigureAwait(false);
                    break;
            }
        }
    }

    private static TdsColumnInfo MapColumnInfo(ColumnFormat column) => new()
    {
        Name = column.Name,
        ClrType = column.Type switch
        {
            TdsDataType.Bit => typeof(bool),
            TdsDataType.Int1 => typeof(byte),
            TdsDataType.Int2 => typeof(short),
            TdsDataType.Int4 => typeof(int),
            TdsDataType.IntN => column.MaxLength switch { 1 => typeof(byte), 2 => typeof(short), _ => typeof(int) },
            TdsDataType.Real => typeof(float),
            TdsDataType.Float8 => typeof(double),
            TdsDataType.Money or TdsDataType.SmallMoney or TdsDataType.Decimal or TdsDataType.Numeric => typeof(decimal),
            TdsDataType.DateTime or TdsDataType.SmallDateTime => typeof(DateTime),
            TdsDataType.VarChar or TdsDataType.Char => typeof(string),
            TdsDataType.Binary or TdsDataType.VarBinary => typeof(byte[]),
            _ => typeof(object),
        },
        Precision = column.Precision,
        Scale = column.Scale,
    };

    /// <summary>
    /// Manda TDS_LOGOUT. No se espera respuesta del servidor (ASE cierra su lado al recibirlo, ver
    /// <see cref="LogoutPacket"/>) — best-effort, nunca lanza. Idempotente.
    /// </summary>
    public async Task LogoutAsync(CancellationToken ct = default)
    {
        if (_loggedOut) return;
        _loggedOut = true;

        try
        {
            await LogoutPacket.SendAsync(_socket.Stream, _options.PacketSize, ct).ConfigureAwait(false);
            _options.Logger?.Debug("Logout enviado.");
        }
        catch (Exception ex)
        {
            // Best-effort: si el envío falla (socket ya roto, etc.) igual se cierra el socket en Dispose.
            _options.Logger?.Warn($"Logout falló (best-effort, se ignora): {ex.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await LogoutAsync().ConfigureAwait(false);
        _socket.Dispose();
    }
}
