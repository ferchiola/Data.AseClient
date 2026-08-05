using Chiola.Tds;

namespace Chiola.Data.AseClient;

/// <summary>Un mensaje de error/info del servidor ASE, ya desenvuelto de <see cref="TdsMessage"/>.</summary>
public sealed class AseError
{
    internal AseError(TdsMessage message)
    {
        MessageNumber = message.Number;
        Severity = message.Severity;
        Message = message.Text;
        IsError = message.IsError;
    }

    public int MessageNumber { get; }
    public byte Severity { get; }
    public string Message { get; }
    public bool IsError { get; }

    public override string ToString() => $"[{MessageNumber}] {Message}";
}
