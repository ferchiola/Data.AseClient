using Chiola.Tds.Protocol.Logging;
using Microsoft.Extensions.Logging;

namespace Chiola.Data.AseClient.Extensions.Logging;

/// <summary>
/// Adapta un <see cref="ILogger"/> de <c>Microsoft.Extensions.Logging</c> a <see cref="ITdsLogger"/>,
/// para pasarlo como <c>Logger</c> de <c>AseConnection</c>/<see cref="Chiola.Tds.TdsConnectionOptions"/>
/// sin que el core del protocolo dependa de este paquete.
/// </summary>
public sealed class MicrosoftExtensionsTdsLogger : ITdsLogger
{
    private readonly ILogger _logger;

    public MicrosoftExtensionsTdsLogger(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public void Trace(string message) => _logger.LogTrace(message);
    public void Debug(string message) => _logger.LogDebug(message);
    public void Warn(string message) => _logger.LogWarning(message);
    public void Error(string message) => _logger.LogError(message);
}
