namespace Chiola.Tds;

/// <summary>
/// Eventos que produce <see cref="TdsConnection.ExecuteAsync"/>. Primer corte (Fase A3) — cubre lo
/// necesario para el ciclo de query básico; la Fase A4 termina de cerrar la fachada pública (RPC,
/// parámetros de salida, capacidades completas) sobre esta misma base.
/// </summary>
public abstract record TdsProtocolEvent;

public sealed record TdsRowSetStarted(IReadOnlyList<TdsColumnInfo> Columns) : TdsProtocolEvent;

/// <summary>Fila ya convertida a tipos CLR — la capa ADO.NET nunca toca un tipo TDS de wire.</summary>
public sealed record TdsRow(object?[] Values) : TdsProtocolEvent;

public sealed record TdsMessage(bool IsError, int Number, byte Severity, string Text) : TdsProtocolEvent;

public sealed record TdsDone(int RowCount, bool MoreResults) : TdsProtocolEvent;

/// <summary>Valor de <c>RETURN</c> de un stored procedure ejecutado vía <c>EXEC @var = proc</c>.</summary>
public sealed record TdsReturnStatus(int Value) : TdsProtocolEvent;

public sealed class TdsColumnInfo
{
    public string Name { get; init; } = string.Empty;
    public Type ClrType { get; init; } = typeof(object);
    public byte Precision { get; init; }
    public byte Scale { get; init; }
}
