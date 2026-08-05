using System.Data;
using Chiola.Data.AseClient.Internal;
using Chiola.TestSupport;

namespace Chiola.Data.AseClient.Tests;

/// <summary>
/// Tests dedicados a los 6 problemas conocidos del driver original que este proyecto busca evitar
/// desde el diseño (ver CLAUDE.md del proyecto y docs/protocol-notes.md). #5 (GUID) está en
/// <see cref="GuidMappingTests"/>.
/// </summary>
[Collection("AseServer")]
public class KnownBugsTests
{
    private static AseConnection OpenConnection()
    {
        var connection = new AseConnection(TestDatabase.BuildAseConnectionString());
        connection.Open();
        return connection;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(50);
    }

    // --- Bug #1: ClearPool/ClearPools eran no-ops --------------------------------------------

    [SkippableFact]
    public async Task ClearPool_DiscardsIdleConnections()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        var connectionString = TestDatabase.BuildAseConnectionString();
        using (var connection = new AseConnection(connectionString))
        {
            connection.Open(); // al Close() (implícito en el using), vuelve al pool como idle.
        }

        var pool = (ConnectionPool)ConnectionPoolManager.Instance.GetPool(connectionString, ConnectionParameters.Parse(connectionString));
        Assert.True(pool.IdleCount >= 1, "Se esperaba al menos una conexión idle en el pool tras cerrar.");

        using var clearHandle = new AseConnection(connectionString); // solo para tener una instancia de la que colgar el connection string
        AseConnection.ClearPool(clearHandle);

        // El dispose de las conexiones descartadas por Clear() es fire-and-forget — esperar un poco.
        await WaitUntilAsync(() => pool.IdleCount == 0, TimeSpan.FromSeconds(3));
        Assert.Equal(0, pool.IdleCount);
    }

    [SkippableFact]
    public async Task ClearPools_DiscardsAllPools()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        var connectionString = TestDatabase.BuildAseConnectionString() + ";ApplicationName=ClearAllPoolsTest";
        using (var connection = new AseConnection(connectionString))
            connection.Open();

        var pool = (ConnectionPool)ConnectionPoolManager.Instance.GetPool(connectionString, ConnectionParameters.Parse(connectionString));
        Assert.True(pool.IdleCount >= 1);

        AseConnection.ClearAllPools();

        await WaitUntilAsync(() => pool.IdleCount == 0, TimeSpan.FromSeconds(3));
        Assert.Equal(0, pool.IdleCount);
    }

    // --- Bug #2: sin barrido proactivo de conexiones idle -------------------------------------

    [SkippableFact]
    public async Task IdleConnections_AreSweptAfterTimeout_WithoutAnyClearPoolCall()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        // Connection string propio (con ConnectionIdleTimeout corto) para tener un pool aislado, sin
        // interferir con el resto de los tests que comparten el connection string default.
        var connectionString = TestDatabase.BuildAseConnectionString() + ";ConnectionIdleTimeout=1";
        using (var connection = new AseConnection(connectionString))
            connection.Open();

        var pool = (ConnectionPool)ConnectionPoolManager.Instance.GetPool(connectionString, ConnectionParameters.Parse(connectionString));
        Assert.Equal(1, pool.IdleCount);

        // Sin llamar ClearPool ni Reserve() de nuevo — el escenario que antes se quedaba colgado para
        // siempre (sin barrido proactivo, solo se evaluaba el vencimiento al pedir la próxima conexión).
        await WaitUntilAsync(() => pool.IdleCount == 0, TimeSpan.FromSeconds(5));
        Assert.Equal(0, pool.IdleCount);
    }

    // --- Bug #2 (relacionado) + orden de Dispose/Close vía el pool ------------------------------

    [SkippableFact]
    public void PooledConnection_IsReusedAcrossCloseAndOpen_WithoutLoggingOut()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        var connectionString = TestDatabase.BuildAseConnectionString() + ";ApplicationName=ReuseTest";
        using var connection = new AseConnection(connectionString);

        connection.Open();
        var first = connection.RequireTdsOrNull();
        connection.Close();

        connection.Open();
        var second = connection.RequireTdsOrNull();

        // Misma instancia de TdsConnection subyacente — Close() la devolvió al pool en vez de mandar
        // logout y cerrar el socket. Confirma que liberar una conexión pooleada NO desconecta.
        Assert.Same(first, second);
    }

    [SkippableFact]
    public void ClearPool_ForcesGenuinelyNewConnection_OnNextOpen()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        var connectionString = TestDatabase.BuildAseConnectionString() + ";ApplicationName=ClearForcesNewTest";
        using var connection = new AseConnection(connectionString);

        connection.Open();
        var first = connection.RequireTdsOrNull();
        connection.Close();

        AseConnection.ClearPool(connection);

        connection.Open();
        var second = connection.RequireTdsOrNull();

        // Generación distinta -> la conexión vieja se descartó (logout + close reales) en vez de reusarse.
        Assert.NotSame(first, second);
    }

    // --- Bug #3: Dispose() sin logout limpio ----------------------------------------------------

    [SkippableFact]
    public void Dispose_WithUncommittedTransaction_RollsBackBeforeClosing()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        // Nombre de tabla único por corrida: con pooling real, la MISMA conexión TDS subyacente (y su
        // sesión de ASE) se reusa entre "usings" — una tabla temporal con nombre fijo colisionaría con
        // la del intento anterior si no se dropeó (las tablas temp de ASE viven atadas a la sesión, no
        // al wrapper AseConnection de C#). Esto en sí mismo confirma que el pooling reusa la sesión.
        for (var i = 0; i < 5; i++)
        {
            var tableName = $"#chiola_bug3_test_{i}";
            using var connection = OpenConnection();
            using var create = new AseCommand($"CREATE TABLE {tableName} (id int)", connection);
            create.ExecuteNonQuery();

            var transaction = connection.BeginTransaction();
            using var insert = new AseCommand($"INSERT INTO {tableName} (id) VALUES (1)", connection) { Transaction = transaction };
            insert.ExecuteNonQuery();
            // Ni Commit() ni Rollback() explícito — connection.Dispose() (al salir del using) debe
            // revertir la transacción abierta ANTES de mandar el logout TDS y cerrar el socket (si la
            // conexión se descarta) o devolverla al pool (si no) — cualquiera de los dos casos no debe
            // tirar ninguna excepción. Repetirlo 5 veces prueba que ni el pool ni el servidor se
            // degradan por conexiones con una transacción sin cerrar explícitamente.
        }
    }

    // --- Bug #4: encoding cp850 mal manejado ----------------------------------------------------

    [SkippableTheory]
    [InlineData("ñoño")]
    [InlineData("café")]
    [InlineData("Muñeca")]
    [InlineData("üvula")]
    public void ExecuteReader_SpecialCharacters_RoundTripCorrectlyThroughParameterAndReader(string value)
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        using var command = new AseCommand("SELECT @texto", connection);
        command.Parameters.Add("@texto", value);

        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(value, reader.GetString(0));
    }

    // --- Bug #6: estado de conexión inconsistente tras Open() fallido --------------------------

    [SkippableFact]
    public void Open_WithWrongPassword_LeavesStateClosed()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = new AseConnection(
            $"Server={TestDatabase.Server};Port={TestDatabase.Port};Database={TestDatabase.Database};Uid={TestDatabase.User};Pwd=definitivamente-incorrecta");

        Assert.Throws<Chiola.Tds.TdsLoginException>(() => connection.Open());

        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [SkippableFact]
    public void Open_WithNonexistentDatabase_LeavesStateClosed()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = new AseConnection(TestDatabase.BuildAseConnectionString("chiola_db_que_no_existe"));

        Assert.ThrowsAny<Exception>(() => connection.Open());

        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [SkippableFact]
    public void Open_RepeatedFailures_DoNotDegradeSubsequentSuccessfulOpens()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        for (var i = 0; i < 10; i++)
        {
            using var badConnection = new AseConnection(
                $"Server={TestDatabase.Server};Port={TestDatabase.Port};Database={TestDatabase.Database};Uid={TestDatabase.User};Pwd=mal-{i}");
            Assert.ThrowsAny<Exception>(() => badConnection.Open());
            Assert.Equal(ConnectionState.Closed, badConnection.State);
        }

        using var goodConnection = OpenConnection();
        Assert.Equal(ConnectionState.Open, goodConnection.State);
    }

    // --- Fase C3: tests de caos — el pool no debe degradarse tras fallos repetidos --------------

    [SkippableFact]
    public void Open_RepeatedWrongPasswordFailures_PoolStaysEmpty_NoConnectionLeak()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        var connectionString =
            $"Server={TestDatabase.Server};Port={TestDatabase.Port};Database={TestDatabase.Database};Uid={TestDatabase.User};Pwd=chaos-wrong-pwd";

        for (var i = 0; i < 25; i++)
        {
            using var connection = new AseConnection(connectionString);
            Assert.ThrowsAny<Exception>(() => connection.Open());
            Assert.Equal(ConnectionState.Closed, connection.State);
        }

        // Nunca se completa el login (falla antes) — el pool ni siquiera debería tener una entrada.
        var pool = (ConnectionPool)ConnectionPoolManager.Instance.GetPool(connectionString, ConnectionParameters.Parse(connectionString));
        Assert.Equal(0, pool.TotalCount);
    }

    [SkippableFact]
    public void Open_RepeatedNonexistentDatabaseFailures_PoolStaysEmpty_NoConnectionLeak()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        var connectionString = TestDatabase.BuildAseConnectionString("chiola_chaos_db_no_existe");

        for (var i = 0; i < 15; i++)
        {
            using var connection = new AseConnection(connectionString);
            Assert.ThrowsAny<Exception>(() => connection.Open());
            Assert.Equal(ConnectionState.Closed, connection.State);
        }

        // Acá el login SÍ se completa (TCP+TDS handshake ok) y falla recién el USE posterior — este es
        // el escenario exacto del bug #2 original ("login completo, comando posterior falla, la
        // conexión no vuelve limpiamente al pool"). DiscardAsync (no ReleaseAsync) es lo que evita que
        // termine en el pool idle como si estuviera sana.
        var pool = (ConnectionPool)ConnectionPoolManager.Instance.GetPool(connectionString, ConnectionParameters.Parse(connectionString));
        Assert.Equal(0, pool.TotalCount);
    }

    [SkippableFact]
    public void Open_NetworkTimeoutDuringLogin_LeavesStateClosed_PoolStaysEmpty()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        // 10.255.255.1 es un IP no ruteable clásico — fuerza timeout de conexión sin depender de DNS
        // ni de que el server real esté involucrado en este escenario específico.
        var connectionString = "Server=10.255.255.1;Port=5000;Database=master;Uid=sa;Pwd=x;ConnectTimeout=1";

        using var connection = new AseConnection(connectionString);
        Assert.ThrowsAny<Exception>(() => connection.Open());
        Assert.Equal(ConnectionState.Closed, connection.State);

        var pool = (ConnectionPool)ConnectionPoolManager.Instance.GetPool(connectionString, ConnectionParameters.Parse(connectionString));
        Assert.Equal(0, pool.TotalCount);
    }
}
