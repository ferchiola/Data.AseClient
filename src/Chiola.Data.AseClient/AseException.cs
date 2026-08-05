using System.Data.Common;

namespace Chiola.Data.AseClient;

public sealed class AseException : DbException
{
    internal AseException(AseErrorCollection errors)
        : base(BuildMessage(errors))
    {
        Errors = errors;
    }

    public AseErrorCollection Errors { get; }

    private static string BuildMessage(AseErrorCollection errors) =>
        errors.Count == 0
            ? "Error de ASE sin detalle."
            : string.Join(Environment.NewLine, errors.Select(e => e.ToString()));
}
