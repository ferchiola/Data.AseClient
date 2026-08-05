namespace Chiola.Tds.Protocol.Framing;

/// <summary>Flags de estado del header de buffer TDS (byte 1).</summary>
[Flags]
internal enum BufferStatus : byte
{
    None = 0x00,

    /// <summary>Último paquete físico de este mensaje lógico (End Of Message).</summary>
    EndOfMessage = 0x01,

    AttentionAck = 0x02,
    Attention = 0x04,
    Event = 0x08,
    Sealed = 0x10,
    Encrypted = 0x20,
}
