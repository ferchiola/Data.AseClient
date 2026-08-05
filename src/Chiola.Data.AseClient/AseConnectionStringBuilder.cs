using System.Data.Common;

namespace Chiola.Data.AseClient;

/// <summary>
/// Builder tipado para el mismo set de claves que entiende <see cref="Internal.ConnectionParameters"/>.
/// No valida contra ASE — solo arma/parsea el string, como cualquier <see cref="DbConnectionStringBuilder"/>.
/// </summary>
public sealed class AseConnectionStringBuilder : DbConnectionStringBuilder
{
    public AseConnectionStringBuilder()
    {
    }

    public AseConnectionStringBuilder(string connectionString)
    {
        ConnectionString = connectionString;
    }

    public string Server
    {
        get => GetStringOrDefault("Server");
        set => this["Server"] = value;
    }

    public int Port
    {
        get => GetInt32OrDefault("Port", 5000);
        set => this["Port"] = value;
    }

    public string Database
    {
        get => GetStringOrDefault("Database");
        set => this["Database"] = value;
    }

    public string Uid
    {
        get => GetStringOrDefault("Uid");
        set => this["Uid"] = value;
    }

    public string Pwd
    {
        get => GetStringOrDefault("Pwd");
        set => this["Pwd"] = value;
    }

    public string? Charset
    {
        get => TryGetValue("Charset", out var value) ? (string)value : null;
        set => this["Charset"] = value;
    }

    public string ApplicationName
    {
        get => GetStringOrDefault("ApplicationName");
        set => this["ApplicationName"] = value;
    }

    public int PacketSize
    {
        get => GetInt32OrDefault("PacketSize", 512);
        set => this["PacketSize"] = value;
    }

    public int ConnectTimeout
    {
        get => GetInt32OrDefault("ConnectTimeout", 15);
        set => this["ConnectTimeout"] = value;
    }

    public bool Pooling
    {
        get => !TryGetValue("Pooling", out var value) || Convert.ToBoolean(value);
        set => this["Pooling"] = value;
    }

    public int ConnectionIdleTimeout
    {
        get => GetInt32OrDefault("ConnectionIdleTimeout", 0);
        set => this["ConnectionIdleTimeout"] = value;
    }

    public int ConnectionLifetime
    {
        get => GetInt32OrDefault("ConnectionLifetime", 0);
        set => this["ConnectionLifetime"] = value;
    }

    private string GetStringOrDefault(string key) => TryGetValue(key, out var value) ? Convert.ToString(value) ?? string.Empty : string.Empty;

    private int GetInt32OrDefault(string key, int defaultValue) => TryGetValue(key, out var value) && int.TryParse(Convert.ToString(value), out var parsed) ? parsed : defaultValue;
}
