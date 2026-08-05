using Chiola.TestSupport;
using Chiola.Tds;

namespace Chiola.Tds.Tests;

[Collection("AseServer")]
public class LoginLogoutTests
{
    private static TdsConnectionOptions BuildOptions() => new()
    {
        Host = TestDatabase.Server,
        Port = TestDatabase.Port,
        Database = TestDatabase.Database,
        Username = TestDatabase.User,
        Password = TestDatabase.Pass,
    };

    [SkippableFact]
    public async Task ConnectAsync_WithValidCredentials_Succeeds_And_ReportsCp850Charset()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());

        Assert.NotNull(connection.ResolvedCharset);
        // Confirmado por EntityFrameworkCore.Ase/DECISIONS.md contra esta misma instancia real.
        Assert.Contains("850", connection.ResolvedCharset.WebName, StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public async Task LogoutAsync_AfterSuccessfulLogin_CompletesWithoutException()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        var connection = await TdsConnection.ConnectAsync(BuildOptions());

        await connection.LogoutAsync(); // no debe tirar

        // Idempotente: llamarlo de nuevo (y Dispose después) tampoco debe tirar.
        await connection.LogoutAsync();
        await connection.DisposeAsync();
    }

    [SkippableFact]
    public async Task ConnectAsync_WithWrongPassword_ThrowsTdsLoginException()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        var options = BuildOptions();
        options.Password = "definitivamente-incorrecta";

        await Assert.ThrowsAsync<TdsLoginException>(() => TdsConnection.ConnectAsync(options));
    }

    [SkippableFact]
    public async Task OpenCloseCycle_Repeated5Times_AllSucceed()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        for (var i = 0; i < 5; i++)
        {
            await using var connection = await TdsConnection.ConnectAsync(BuildOptions());
        }
    }
}
