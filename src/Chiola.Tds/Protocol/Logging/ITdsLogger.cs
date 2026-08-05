namespace Chiola.Tds.Protocol.Logging;

/// <summary>
/// Interfaz mínima de logging del protocolo — deliberadamente sin depender de
/// <c>Microsoft.Extensions.Logging</c> en el core (ver <c>Chiola.Data.AseClient.Extensions.Logging</c>
/// para un adaptador opcional). Sin instancia (<see cref="NullTdsLogger"/> por defecto) no se loguea
/// nada — el costo de tener un logger inyectable es opt-in.
/// </summary>
public interface ITdsLogger
{
    void Trace(string message);
    void Debug(string message);
    void Warn(string message);
    void Error(string message);
}

internal sealed class NullTdsLogger : ITdsLogger
{
    public static readonly NullTdsLogger Instance = new();

    public void Trace(string message)
    {
    }

    public void Debug(string message)
    {
    }

    public void Warn(string message)
    {
    }

    public void Error(string message)
    {
    }
}
