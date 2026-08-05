using Chiola.Tds;

namespace Chiola.Data.AseClient.Internal;

/// <summary>
/// Interfaz de pool — definida ya en la Fase B aunque la implementación real (con generación,
/// barrido idle, etc.) recién llega en la Fase C. <see cref="NoOpConnectionPool"/> la satisface hoy
/// para que <see cref="AseConnection"/> no tenga que cambiar sus call sites cuando llegue el pool de verdad.
/// </summary>
internal interface IConnectionPool
{
    Task<TdsConnection> ReserveAsync(TdsConnectionOptions options, CancellationToken ct);

    /// <summary>La conexión está sana y se puede reusar — vuelve al pool (o se cierra si está vencida/es de una generación vieja).</summary>
    Task ReleaseAsync(TdsConnection connection, CancellationToken ct);

    /// <summary>
    /// La conexión NO está sana (ej. falló un paso posterior al login, como un <c>USE</c> a una base
    /// inexistente) — se cierra de verdad, nunca vuelve al pool. Distinto de <see cref="ReleaseAsync"/>
    /// a propósito: devolverla como si estuviera sana dejaría una conexión rota disponible para el
    /// próximo <see cref="ReserveAsync"/>, exactamente el tipo de fuga que este proyecto busca evitar.
    /// </summary>
    Task DiscardAsync(TdsConnection connection, CancellationToken ct);

    /// <summary>Equivalente a <c>AseConnection.ClearPool()</c>.</summary>
    void Clear();
}
