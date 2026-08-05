using System.Data;
using System.Data.Common;

namespace Chiola.Data.AseClient;

public sealed class AseParameter : DbParameter
{
    private AseDbType _aseDbType = AseDbType.VarChar;
    private DbType _dbType = DbType.String;
    private bool _dbTypeExplicit;
    private string _parameterName = string.Empty;

    public AseParameter()
    {
    }

    public AseParameter(string parameterName, object? value)
    {
        ParameterName = parameterName;
        Value = value;
    }

    public AseParameter(string parameterName, AseDbType aseDbType)
    {
        ParameterName = parameterName;
        AseDbType = aseDbType;
    }

    public AseDbType AseDbType
    {
        get => _aseDbType;
        set
        {
            _aseDbType = value;
            _dbType = MapToDbType(value);
            _dbTypeExplicit = true;
        }
    }

    public override DbType DbType
    {
        get => _dbType;
        set
        {
            _dbType = value;
            _aseDbType = MapToAseDbType(value);
            _dbTypeExplicit = true;
        }
    }

    public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
    public override bool IsNullable { get; set; }

    public override string ParameterName
    {
        get => _parameterName;
        set => _parameterName = value ?? string.Empty;
    }

    public override int Size { get; set; }

    private string _sourceColumn = string.Empty;

    public override string SourceColumn
    {
        get => _sourceColumn;
        set => _sourceColumn = value ?? string.Empty;
    }
    public override bool SourceColumnNullMapping { get; set; }

    /// <summary>
    /// DbParameter.SourceVersion tiene una implementación base "falsa" — acepta el set pero el get
    /// siempre devuelve DataRowVersion.Default si no se overridea, sin persistir el valor real. Eso
    /// rompe a AseCommandBuilder: el WHERE generado para el UPDATE necesita leer la columna con
    /// DataRowVersion.Original (el valor previo a la edición en memoria), pero sin este override
    /// siempre se lee con la versión Current/Default — la fila ya editada — y el UPDATE no matchea
    /// ninguna fila real (0 rows affected). Bug real encontrado al probar el ciclo completo
    /// Fill→editar→Update contra una tabla real (Fase D).
    /// </summary>
    public override DataRowVersion SourceVersion { get; set; } = DataRowVersion.Current;
    public override object? Value { get; set; }

    public override byte Precision { get; set; }
    public override byte Scale { get; set; }

    public override void ResetDbType()
    {
        _dbType = DbType.String;
        _aseDbType = AseDbType.VarChar;
        _dbTypeExplicit = false;
    }

    /// <summary>True si <see cref="AseDbType"/>/<see cref="DbType"/> se seteó a mano — si no, se infiere de <see cref="Value"/> al ejecutar.</summary>
    internal bool HasExplicitType => _dbTypeExplicit;

    private static DbType MapToDbType(AseDbType aseDbType) => aseDbType switch
    {
        AseDbType.Bit => DbType.Boolean,
        AseDbType.TinyInt => DbType.Byte,
        AseDbType.SmallInt => DbType.Int16,
        AseDbType.Int => DbType.Int32,
        AseDbType.BigInt => DbType.Int64,
        AseDbType.Real => DbType.Single,
        AseDbType.Float => DbType.Double,
        AseDbType.Money or AseDbType.SmallMoney or AseDbType.Decimal or AseDbType.Numeric => DbType.Decimal,
        AseDbType.DateTime or AseDbType.SmallDateTime => DbType.DateTime,
        AseDbType.Char => DbType.AnsiStringFixedLength,
        AseDbType.VarChar or AseDbType.Text => DbType.AnsiString,
        AseDbType.Binary => DbType.Binary,
        AseDbType.VarBinary or AseDbType.Image => DbType.Binary,
        AseDbType.Guid => DbType.Guid,
        _ => DbType.Object,
    };

    private static AseDbType MapToAseDbType(DbType dbType) => dbType switch
    {
        DbType.Boolean => AseDbType.Bit,
        DbType.Byte or DbType.SByte => AseDbType.TinyInt,
        DbType.Int16 or DbType.UInt16 => AseDbType.SmallInt,
        DbType.Int32 or DbType.UInt32 => AseDbType.Int,
        DbType.Int64 or DbType.UInt64 => AseDbType.BigInt,
        DbType.Single => AseDbType.Real,
        DbType.Double => AseDbType.Float,
        DbType.Decimal or DbType.Currency => AseDbType.Decimal,
        DbType.DateTime or DbType.DateTime2 or DbType.Date => AseDbType.DateTime,
        DbType.AnsiStringFixedLength or DbType.StringFixedLength => AseDbType.Char,
        DbType.AnsiString or DbType.String => AseDbType.VarChar,
        DbType.Binary => AseDbType.VarBinary,
        DbType.Guid => AseDbType.Guid,
        _ => AseDbType.VarChar,
    };

    /// <summary>
    /// <see cref="AseDbType"/> efectivo a usar al formatear el literal — el explícito si se seteó,
    /// si no se infiere del tipo CLR de <see cref="Value"/> (nunca automático hacia <see cref="AseDbType.Guid"/>,
    /// que siempre requiere que el consumidor lo pida a propósito).
    /// </summary>
    internal AseDbType ResolveEffectiveType()
    {
        if (_dbTypeExplicit) return _aseDbType;

        return Value switch
        {
            bool => AseDbType.Bit,
            byte or sbyte => AseDbType.TinyInt,
            short or ushort => AseDbType.SmallInt,
            int or uint => AseDbType.Int,
            long or ulong => AseDbType.BigInt,
            float => AseDbType.Real,
            double => AseDbType.Float,
            decimal => AseDbType.Decimal,
            DateTime => AseDbType.DateTime,
            byte[] => AseDbType.VarBinary,
            Guid => AseDbType.VarBinary, // sin pedido explícito, un Guid viaja como su representación binaria cruda — nunca se asume AseDbType.Guid solo.
            _ => AseDbType.VarChar,
        };
    }
}
