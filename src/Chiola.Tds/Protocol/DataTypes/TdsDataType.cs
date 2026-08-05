namespace Chiola.Tds.Protocol.DataTypes;

/// <summary>
/// Tipo de dato TDS a nivel wire. Valores confirmados empíricamente contra ASE 16.1 real (dumps de
/// bytes crudos, ver docs/protocol-notes.md) — Fase A4 cubre la matriz requerida por el prompt
/// original salvo Text/Image (diferidos, requieren manejo especial de TEXTPTR fuera del alcance de
/// esta fase) y las variantes "N" (nullable) de Float/Money/DateTime (solo se confirmó `IntN`).
/// </summary>
internal enum TdsDataType : byte
{
    Bit = 0x32,
    Int1 = 0x30,
    Int2 = 0x34,
    Int4 = 0x38,
    IntN = 0x26,
    Real = 0x3B,
    Float8 = 0x3E,
    Money = 0x3C,
    SmallMoney = 0x7A,
    DateTime = 0x3D,
    SmallDateTime = 0x3A,
    VarChar = 0x27,
    Char = 0x2F,
    Binary = 0x2D,
    VarBinary = 0x25,

    /// <summary>Confirmado con un literal sin precisión/escala explícita (ej. <c>SELECT 3.5</c>) — ASE lo tipa como "numeric".</summary>
    Numeric = 0x6C,

    /// <summary>Confirmado con <c>CAST(x AS DECIMAL(p,s))</c> explícito — mismo formato de wire que <see cref="Numeric"/>, type byte distinto.</summary>
    Decimal = 0x6A,
}
