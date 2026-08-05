using Microsoft.Extensions.Configuration;

namespace Chiola.TestSupport;

/// <summary>
/// Resuelve los datos de conexión al ASE de test. Orden: variable de entorno
/// <c>ASE_TEST_CONNECTION_STRING</c> (no usada todavía, reservada para CI), luego
/// <c>DatabaseLoginDetails.json</c> (gitignored, copiar desde el <c>.example.json</c>).
/// </summary>
public static class TestDatabase
{
    public static string Server { get; }
    public static int Port { get; }
    public static string Database { get; }
    public static string User { get; }
    public static string Pass { get; }

    /// <summary>Motivo por el que la suite de integración debería saltearse, o null si está disponible.</summary>
    public static string? UnavailableReason { get; }

    static TestDatabase()
    {
        var envConnectionString = Environment.GetEnvironmentVariable("ASE_TEST_CONNECTION_STRING");
        if (!string.IsNullOrEmpty(envConnectionString))
        {
            // Formato simple key=value;key=value, mismo shape que DatabaseLoginDetails.json.
            var parts = envConnectionString.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2))
                .ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);

            Server = parts.GetValueOrDefault("Server", "");
            Port = int.TryParse(parts.GetValueOrDefault("Port"), out var envPort) ? envPort : 5000;
            Database = parts.GetValueOrDefault("Database", "master");
            User = parts.GetValueOrDefault("User", "");
            Pass = parts.GetValueOrDefault("Pass", "");
            UnavailableReason = string.IsNullOrEmpty(Server) ? "ASE_TEST_CONNECTION_STRING mal formada." : null;
            return;
        }

        var configPath = Path.Combine(AppContext.BaseDirectory, "DatabaseLoginDetails.json");
        if (!File.Exists(configPath))
        {
            Server = Database = User = Pass = "";
            Port = 5000;
            UnavailableReason =
                $"No se encontró {configPath}. Copiá DatabaseLoginDetails.example.json a " +
                "DatabaseLoginDetails.json (gitignored) con los datos reales del ASE de test.";
            return;
        }

        var config = new ConfigurationBuilder().AddJsonFile(configPath).Build();
        Server = config["Server"] ?? "";
        Port = int.TryParse(config["Port"], out var port) ? port : 5000;
        Database = config["Database"] ?? "master";
        User = config["User"] ?? "";
        Pass = config["Pass"] ?? "";
        UnavailableReason = string.IsNullOrEmpty(Server) ? $"{configPath} no tiene un valor válido para Server." : null;
    }

    public static string BuildAseConnectionString(string? database = null) =>
        $"Server={Server};Port={Port};Database={database ?? Database};Uid={User};Pwd={Pass}";
}
