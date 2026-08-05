using System.Collections;

namespace Chiola.Data.AseClient;

public sealed class AseErrorCollection : IReadOnlyList<AseError>
{
    private readonly List<AseError> _errors;

    internal AseErrorCollection(IEnumerable<AseError> errors)
    {
        _errors = errors.ToList();
    }

    public AseError this[int index] => _errors[index];
    public int Count => _errors.Count;

    public IEnumerator<AseError> GetEnumerator() => _errors.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
