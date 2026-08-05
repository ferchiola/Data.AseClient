namespace Chiola.Tds.Protocol.Framing;

/// <summary>
/// Tipo de buffer TDS (byte 0 del header de 8 bytes de cada paquete físico). Valores del protocolo
/// TDS 5.0/4.2 tal como los usa Sybase ASE (documentados en las implementaciones de referencia del
/// protocolo, ej. FreeTDS).
/// </summary>
internal enum BufferType : byte
{
    Language = 0x01,
    Login = 0x02,
    Rpc = 0x03,
    Reply = 0x04,
    Cancel = 0x06,
    Bulk = 0x07,
    Setup = 0x08,
    Close = 0x09,
    Error = 0x0A,
    ProtocolAck = 0x0B,
    Echo = 0x0C,
    Logout = 0x0D,
    EndParam = 0x0E,
    Normal = 0x0F,
}
