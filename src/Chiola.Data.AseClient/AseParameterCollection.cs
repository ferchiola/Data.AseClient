using System.Collections;
using System.Data.Common;

namespace Chiola.Data.AseClient;

public sealed class AseParameterCollection : DbParameterCollection
{
    private readonly List<AseParameter> _items = new();

    public override int Count => _items.Count;
    public override object SyncRoot { get; } = new();

    public AseParameter Add(string parameterName, object? value)
    {
        var parameter = new AseParameter(parameterName, value);
        Add(parameter);
        return parameter;
    }

    public AseParameter Add(string parameterName, AseDbType aseDbType)
    {
        var parameter = new AseParameter(parameterName, aseDbType);
        Add(parameter);
        return parameter;
    }

    public override int Add(object value)
    {
        _items.Add(RequireAseParameter(value));
        return _items.Count - 1;
    }

    public override void AddRange(Array values)
    {
        foreach (var value in values) Add(value!);
    }

    public override void Clear() => _items.Clear();

    public override bool Contains(object value) => value is AseParameter p && _items.Contains(p);

    public override bool Contains(string value) => IndexOf(value) >= 0;

    public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);

    public override IEnumerator GetEnumerator() => _items.GetEnumerator();

    public override int IndexOf(object value) => value is AseParameter p ? _items.IndexOf(p) : -1;

    public override int IndexOf(string parameterName)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (string.Equals(NormalizeName(_items[i].ParameterName), NormalizeName(parameterName), StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    public override void Insert(int index, object value) => _items.Insert(index, RequireAseParameter(value));

    public override void Remove(object value)
    {
        if (value is AseParameter p) _items.Remove(p);
    }

    public override void RemoveAt(int index) => _items.RemoveAt(index);

    public override void RemoveAt(string parameterName)
    {
        var index = IndexOf(parameterName);
        if (index >= 0) RemoveAt(index);
    }

    protected override DbParameter GetParameter(int index) => _items[index];

    protected override DbParameter GetParameter(string parameterName)
    {
        var index = IndexOf(parameterName);
        if (index < 0) throw new IndexOutOfRangeException($"No existe un parámetro llamado '{parameterName}'.");
        return _items[index];
    }

    protected override void SetParameter(int index, DbParameter value) => _items[index] = RequireAseParameter(value);

    protected override void SetParameter(string parameterName, DbParameter value)
    {
        var index = IndexOf(parameterName);
        if (index < 0) Add(value);
        else SetParameter(index, value);
    }

    private static AseParameter RequireAseParameter(object value) =>
        value as AseParameter ?? throw new ArgumentException($"Se esperaba un {nameof(AseParameter)}.", nameof(value));

    private static string NormalizeName(string name) => name.StartsWith("@", StringComparison.Ordinal) ? name.Substring(1) : name;
}
