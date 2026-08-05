namespace Chiola.Tds.Protocol.Tokens;

/// <summary>
/// Valores de token de respuesta TDS 5.0. Se completa incrementalmente — Fase A2 solo necesita el
/// subconjunto del ciclo de login; el resto (result sets, RPC, etc.) se agrega en A3/A4.
/// </summary>
internal enum TokenType : byte
{
    Row = 0xD1,
    LoginAck = 0xAD,
    Control = 0xAE,
    RowFormat = 0xEE,
    Capability = 0xE2,
    EnvChange = 0xE3,
    Eed = 0xE5,
    ReturnStatus = 0x79,
    Done = 0xFD,
    DoneProc = 0xFE,
    DoneInProc = 0xFF,
}
