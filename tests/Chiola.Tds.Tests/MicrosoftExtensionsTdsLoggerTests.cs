using Chiola.Data.AseClient.Extensions.Logging;
using Microsoft.Extensions.Logging;

namespace Chiola.Tds.Tests;

public class MicrosoftExtensionsTdsLoggerTests
{
    private sealed class FakeLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => throw new NotSupportedException();
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    [Theory]
    [InlineData(nameof(Chiola.Tds.Protocol.Logging.ITdsLogger.Trace), LogLevel.Trace)]
    [InlineData(nameof(Chiola.Tds.Protocol.Logging.ITdsLogger.Debug), LogLevel.Debug)]
    [InlineData(nameof(Chiola.Tds.Protocol.Logging.ITdsLogger.Warn), LogLevel.Warning)]
    [InlineData(nameof(Chiola.Tds.Protocol.Logging.ITdsLogger.Error), LogLevel.Error)]
    public void EachMethod_MapsToExpectedLogLevel(string method, LogLevel expectedLevel)
    {
        var fake = new FakeLogger();
        Chiola.Tds.Protocol.Logging.ITdsLogger adapter = new MicrosoftExtensionsTdsLogger(fake);

        switch (method)
        {
            case nameof(Chiola.Tds.Protocol.Logging.ITdsLogger.Trace): adapter.Trace("hola"); break;
            case nameof(Chiola.Tds.Protocol.Logging.ITdsLogger.Debug): adapter.Debug("hola"); break;
            case nameof(Chiola.Tds.Protocol.Logging.ITdsLogger.Warn): adapter.Warn("hola"); break;
            case nameof(Chiola.Tds.Protocol.Logging.ITdsLogger.Error): adapter.Error("hola"); break;
        }

        var entry = Assert.Single(fake.Entries);
        Assert.Equal(expectedLevel, entry.Level);
        Assert.Equal("hola", entry.Message);
    }

    [Fact]
    public void Constructor_WithNullLogger_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new MicrosoftExtensionsTdsLogger(null!));
    }
}
