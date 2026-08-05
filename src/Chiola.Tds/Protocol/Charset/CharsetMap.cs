using System.Text;

namespace Chiola.Tds.Protocol.Charset;

/// <summary>
/// Mapa explícito de nombres de charset TDS/Sybase a <see cref="Encoding"/> de .NET (no asume 1:1),
/// y registro automático del proveedor de code pages legacy — el consumidor de esta librería nunca
/// debería tener que llamar <see cref="Encoding.RegisterProvider"/> a mano para que <c>cp850</c>
/// (default típico de instalaciones ASE en Windows) u otros charsets DOS/Windows legacy funcionen.
/// </summary>
internal static class CharsetMap
{
    private static readonly object RegisterLock = new();
    private static bool _providerRegistered;

    private static readonly Dictionary<string, string> NameToDotNetName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cp850"] = "IBM850",
        ["cp437"] = "IBM437",
        ["cp1251"] = "windows-1251",
        ["cp1252"] = "windows-1252",
        ["windows-1252"] = "windows-1252",
        ["iso_1"] = "iso-8859-1",
        ["iso88591"] = "iso-8859-1",
        ["iso-8859-1"] = "iso-8859-1",
        ["utf8"] = "utf-8",
        ["utf-8"] = "utf-8",
        ["ascii_8"] = "us-ascii",
        ["roman8"] = "iso-8859-1", // aproximación conservadora — sin confirmar contra un server con este charset real
        ["big5"] = "big5",
    };

    static CharsetMap()
    {
        EnsureCodePagesProviderRegistered();
    }

    /// <summary>Idempotente — seguro de llamar múltiples veces, incluso concurrentemente.</summary>
    public static void EnsureCodePagesProviderRegistered()
    {
        if (_providerRegistered) return;
        lock (RegisterLock)
        {
            if (_providerRegistered) return;
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            }
            catch (InvalidOperationException)
            {
                // Registro global de proceso — si otro consumidor en el mismo proceso ya lo registró, seguimos.
            }

            _providerRegistered = true;
        }
    }

    /// <summary>
    /// Resuelve un nombre de charset TDS (ej. <c>cp850</c>, <c>iso_1</c>) al <see cref="Encoding"/>
    /// .NET correspondiente. Si <paramref name="tdsCharsetName"/> es null/vacío, devuelve un
    /// fallback conservador (iso-8859-1) — no debería pasar en la práctica ya que el servidor
    /// siempre reporta un charset por <c>ENVCHANGE</c> durante el login.
    /// </summary>
    public static Encoding Resolve(string? tdsCharsetName)
    {
        EnsureCodePagesProviderRegistered();

        if (string.IsNullOrWhiteSpace(tdsCharsetName))
            return Encoding.GetEncoding("iso-8859-1");

        // netstandard2.0 no trae [NotNullWhen] en string.IsNullOrWhiteSpace, así que el flujo de
        // nullabilidad no lo estrecha ahí — ya se descartó null/vacío arriba.
        var dotNetName = NameToDotNetName.TryGetValue(tdsCharsetName!, out var mapped) ? mapped : tdsCharsetName!;
        return Encoding.GetEncoding(dotNetName);
    }
}
