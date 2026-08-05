using System.Data;
using System.Data.Common;

namespace Chiola.Data.AseClient;

/// <summary>
/// Genera INSERT/UPDATE/DELETE a partir del esquema de un SELECT, para usar con
/// <see cref="AseDataAdapter"/>'s <c>Update(DataSet)</c> — patrón estándar de
/// <see cref="DbCommandBuilder"/>.
///
/// Los delimitadores de identificador (<c>QuotePrefix</c>/<c>QuoteSuffix</c>) quedan vacíos por
/// defecto (sin entrecomillado), a diferencia de SQL Server (<c>[ ]</c>). Motivo confirmado contra
/// el servidor real (Fase D): <see cref="DbCommandBuilder"/> arma el nombre de tabla base
/// internamente concatenando esos dos valores directamente alrededor del nombre, SIN pasar por el
/// método virtual <see cref="QuoteIdentifier"/> (confirmado instrumentando la llamada — nunca se
/// invoca en este camino) — así que no hay forma de interceptar/excluir ahí el caso de una
/// <c>#tabla</c> temporaria, que ASE rechaza explícitamente entrecomillada ("is illegal because its
/// first character is '#'", error 180). Dejar los delimitadores vacíos evita el problema para
/// cualquier tabla, a costa de no soportar identificadores que necesiten entrecomillado (palabras
/// reservadas, espacios) — aceptable para esta fase; un consumidor que lo necesite puede setearlos
/// explícitamente sabiendo que no aplica a tablas temporarias.
/// </summary>
public sealed class AseCommandBuilder : DbCommandBuilder
{
    public AseCommandBuilder()
    {
        QuotePrefix = string.Empty;
        QuoteSuffix = string.Empty;
    }

    public AseCommandBuilder(AseDataAdapter adapter) : this()
    {
        DataAdapter = adapter;
    }

    public new AseDataAdapter? DataAdapter
    {
        get => (AseDataAdapter?)base.DataAdapter;
        set => base.DataAdapter = value;
    }

    protected override void ApplyParameterInfo(DbParameter parameter, DataRow row, StatementType statementType, bool whereClause)
    {
        var p = (AseParameter)parameter;
        if (row[SchemaTableColumn.ProviderType] is AseDbType aseDbType)
            p.AseDbType = aseDbType;
    }

    // DbCommandBuilder.QuoteIdentifier/UnquoteIdentifier no tienen una implementación de base
    // funcional — el default de la clase abstracta tira NotSupportedException si no se overridea,
    // y DbDataAdapter.Update lo necesita para armar el WHERE de la clave primaria. Bug real
    // encontrado al probar el ciclo completo Fill→Update contra una tabla real (Fase D).
    public override string QuoteIdentifier(string unquotedIdentifier)
    {
        if (unquotedIdentifier is null) throw new ArgumentNullException(nameof(unquotedIdentifier));

        // ASE rechaza explícitamente entrecomillar un identificador que empieza con '#' — "is illegal
        // because its first character is '#', which is ambiguous" (error 180, confirmado contra el
        // servidor real al generar un UPDATE sobre una #tabla temporaria vía AseCommandBuilder, Fase
        // D). '#' ya tiene significado especial (tabla temporaria) en ASE, así que un identificador
        // que empieza con eso se devuelve sin entrecomillar — el propio nombre ya es inambiguo.
        if (unquotedIdentifier.StartsWith("#", StringComparison.Ordinal))
            return unquotedIdentifier;

        return QuotePrefix + unquotedIdentifier.Replace(QuoteSuffix, QuoteSuffix + QuoteSuffix) + QuoteSuffix;
    }

    public override string UnquoteIdentifier(string quotedIdentifier)
    {
        if (quotedIdentifier is null) throw new ArgumentNullException(nameof(quotedIdentifier));
        var unquoted = quotedIdentifier;
        if (unquoted.StartsWith(QuotePrefix, StringComparison.Ordinal))
            unquoted = unquoted.Substring(QuotePrefix.Length);
        if (unquoted.EndsWith(QuoteSuffix, StringComparison.Ordinal))
            unquoted = unquoted.Substring(0, unquoted.Length - QuoteSuffix.Length);
        return unquoted.Replace(QuoteSuffix + QuoteSuffix, QuoteSuffix);
    }

    protected override string GetParameterName(int parameterOrdinal) => "@p" + parameterOrdinal.ToString(System.Globalization.CultureInfo.InvariantCulture);

    protected override string GetParameterName(string parameterName) => "@" + parameterName;

    protected override string GetParameterPlaceholder(int parameterOrdinal) => GetParameterName(parameterOrdinal);

    protected override void SetRowUpdatingHandler(DbDataAdapter adapter)
    {
        if (adapter is not AseDataAdapter ase)
            throw new ArgumentException($"Se esperaba un {nameof(AseDataAdapter)}.", nameof(adapter));

        ase.RowUpdating += OnRowUpdating;
    }

    private void OnRowUpdating(object? sender, RowUpdatingEventArgs e) => RowUpdatingHandler(e);
}
