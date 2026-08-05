namespace Chiola.Data.AseClient;

/// <summary>
/// Tipos de dato de la superficie pública ADO.NET. <see cref="Guid"/> es una adición explícita y
/// opt-in de este driver — ASE no tiene un tipo wire nativo de UUID, así que un parámetro/columna
/// <c>binary(16)</c> solo se interpreta como <see cref="Guid"/> cuando el consumidor lo pide
/// explícitamente (acá, o llamando <c>AseDataReader.GetGuid</c>), nunca de forma automática/silenciosa.
/// </summary>
public enum AseDbType
{
    Bit,
    TinyInt,
    SmallInt,
    Int,
    BigInt,
    Real,
    Float,
    Money,
    SmallMoney,
    DateTime,
    SmallDateTime,
    Char,
    VarChar,
    Text,
    Binary,
    VarBinary,
    Image,
    Decimal,
    Numeric,

    /// <summary>Mapea a <c>binary(16)</c> en el servidor — ver el comentario de la clase.</summary>
    Guid,
}
