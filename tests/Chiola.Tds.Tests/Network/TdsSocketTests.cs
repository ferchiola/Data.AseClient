using Chiola.TestSupport;
using Chiola.Tds.Network;

namespace Chiola.Tds.Tests.Network;

[Collection("AseServer")]
public class TdsSocketTests
{
    [SkippableFact]
    public async Task ConnectAsync_ToRealAseServer_Succeeds()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var socket = await TdsSocket.ConnectAsync(TestDatabase.Server, TestDatabase.Port, TimeSpan.FromSeconds(10));

        Assert.NotNull(socket.Stream);
    }

    [Fact]
    public async Task ConnectAsync_ToUnreachableHost_TimesOut()
    {
        // 10.255.255.1 es un IP no ruteable clásico para forzar timeout de conexión sin depender de DNS.
        await Assert.ThrowsAsync<TimeoutException>(() =>
            TdsSocket.ConnectAsync("10.255.255.1", 5000, TimeSpan.FromMilliseconds(500)));
    }
}
