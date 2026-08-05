namespace Chiola.Data.AseClient;

public sealed class AseInfoMessageEventArgs : EventArgs
{
    internal AseInfoMessageEventArgs(AseErrorCollection errors)
    {
        Errors = errors;
    }

    public AseErrorCollection Errors { get; }

    public override string ToString() => string.Join(Environment.NewLine, Errors.Select(e => e.ToString()));
}
