using Chiola.Tds;
using Chiola.Tds.Protocol.Logging;

namespace Chiola.Data.AseClient.Internal;

/// <summary>
/// Parser mínimo de connection string (<c>Clave=Valor;Clave=Valor</c>). No es un
/// <see cref="System.Data.Common.DbConnectionStringBuilder"/> completo — eso llega en la Fase D;
/// acá alcanza con lo necesario para resolver <see cref="TdsConnectionOptions"/>.
/// </summary>
internal sealed class ConnectionParameters
{
    private static readonly Dictionary<string, string> KeyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Data Source"] = "Server",
        ["Host"] = "Server",
        ["Initial Catalog"] = "Database",
        ["User ID"] = "Uid",
        ["User"] = "Uid",
        ["Password"] = "Pwd",
        ["Application Name"] = "ApplicationName",
        ["Connection Timeout"] = "ConnectTimeout",
        ["Connect Timeout"] = "ConnectTimeout",
    };

    public string Server { get; private set; } = string.Empty;
    public int Port { get; private set; } = 5000;
    public string Database { get; private set; } = string.Empty;
    public string Uid { get; private set; } = string.Empty;
    public string Pwd { get; private set; } = string.Empty;
    public string? Charset { get; private set; }
    public string ApplicationName { get; private set; } = "Chiola.Data.AseClient";
    public string Language { get; private set; } = string.Empty;
    public int PacketSize { get; private set; } = 512;
    public TimeSpan ConnectTimeout { get; private set; } = TimeSpan.FromSeconds(15);

    /// <summary>Default true, como el resto de los proveedores ADO.NET. <c>Pooling=false</c> fuerza <see cref="NoOpConnectionPool"/> (siempre abre/cierra directo).</summary>
    public bool Pooling { get; private set; } = true;

    /// <summary>Null (deshabilitado) por default — solo se activa el barrido idle si se configura explícitamente.</summary>
    public TimeSpan? ConnectionIdleTimeout { get; private set; }

    /// <summary>Null (deshabilitado) por default.</summary>
    public TimeSpan? ConnectionLifetime { get; private set; }

    public static ConnectionParameters Parse(string connectionString)
    {
        var result = new ConnectionParameters();
        if (string.IsNullOrWhiteSpace(connectionString)) return result;

        foreach (var pair in connectionString.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var separatorIndex = pair.IndexOf('=');
            if (separatorIndex <= 0) continue;

            var key = pair.Substring(0, separatorIndex).Trim();
            var value = pair.Substring(separatorIndex + 1).Trim();
            if (KeyAliases.TryGetValue(key, out var canonical)) key = canonical;

            switch (key.ToUpperInvariant())
            {
                case "SERVER": result.Server = value; break;
                case "PORT": if (int.TryParse(value, out var port)) result.Port = port; break;
                case "DATABASE": result.Database = value; break;
                case "UID": result.Uid = value; break;
                case "PWD": result.Pwd = value; break;
                case "CHARSET": result.Charset = value; break;
                case "APPLICATIONNAME": result.ApplicationName = value; break;
                case "LANGUAGE": result.Language = value; break;
                case "PACKETSIZE": if (int.TryParse(value, out var packetSize)) result.PacketSize = packetSize; break;
                case "CONNECTTIMEOUT": if (int.TryParse(value, out var seconds)) result.ConnectTimeout = TimeSpan.FromSeconds(seconds); break;
                case "POOLING": if (bool.TryParse(value, out var pooling)) result.Pooling = pooling; break;
                case "CONNECTIONIDLETIMEOUT": if (int.TryParse(value, out var idleSeconds) && idleSeconds > 0) result.ConnectionIdleTimeout = TimeSpan.FromSeconds(idleSeconds); break;
                case "CONNECTIONLIFETIME": if (int.TryParse(value, out var lifetimeSeconds) && lifetimeSeconds > 0) result.ConnectionLifetime = TimeSpan.FromSeconds(lifetimeSeconds); break;
                // Claves desconocidas se ignoran a propósito — mismo criterio "no crashear" que el resto del driver.
            }
        }

        return result;
    }

    public TdsConnectionOptions ToTdsOptions(ITdsLogger? logger) => new()
    {
        Host = Server,
        Port = Port,
        Database = Database,
        Username = Uid,
        Password = Pwd,
        Charset = Charset,
        ApplicationName = ApplicationName,
        Language = Language,
        PacketSize = PacketSize,
        ConnectTimeout = ConnectTimeout,
        Logger = logger,
    };
}
