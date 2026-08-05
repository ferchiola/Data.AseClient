namespace Chiola.Tds;

/// <summary>Fallo estructurado durante el handshake de login TDS — no una excepción genérica de parseo.</summary>
public sealed class TdsLoginException : Exception
{
    public TdsLoginException(string message) : base(message)
    {
    }

    public TdsLoginException(string message, Exception inner) : base(message, inner)
    {
    }
}
