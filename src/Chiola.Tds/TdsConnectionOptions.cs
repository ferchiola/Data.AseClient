using Chiola.Tds.Protocol.Logging;

namespace Chiola.Tds;

/// <summary>
/// Opciones de conexión a nivel protocolo. Se amplía en fases posteriores (A4 agrega lo necesario
/// para RPC/BCP); esta primera versión (Fase A2) cubre lo necesario para login/logout/charset.
/// </summary>
public sealed class TdsConnectionOptions
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 5000;

    /// <summary>Base de datos inicial deseada. Fase A2 solo la registra — el cambio efectivo (USE) llega en A3, cuando existe soporte de comandos de lenguaje.</summary>
    public string Database { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    /// <summary>Override explícito de charset. Si es null, se usa el que reporte el servidor vía ENVCHANGE.</summary>
    public string? Charset { get; set; }

    public string ServerName { get; set; } = string.Empty;
    public string ApplicationName { get; set; } = "Chiola.Data.AseClient";
    public string Language { get; set; } = string.Empty;
    public int PacketSize { get; set; } = 512;
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Opcional. Si es null, los tokens desconocidos se saltan en silencio (sin registrar nada).</summary>
    public ITdsLogger? Logger { get; set; }
}
