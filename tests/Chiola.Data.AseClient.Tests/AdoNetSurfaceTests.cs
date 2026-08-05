using System.Data;
using System.Data.Common;
using Chiola.TestSupport;

namespace Chiola.Data.AseClient.Tests;

[Collection("AseServer")]
public class AdoNetSurfaceTests
{
    private static AseConnection OpenConnection()
    {
        var connection = new AseConnection(TestDatabase.BuildAseConnectionString());
        connection.Open();
        return connection;
    }

    [SkippableFact]
    public void AseClientFactory_CreatesWorkingInstances()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        var factory = AseClientFactory.Instance;

        using var connection = (AseConnection)factory.CreateConnection()!;
        connection.ConnectionString = TestDatabase.BuildAseConnectionString();
        connection.Open();

        using var command = factory.CreateCommand()!;
        command.Connection = connection;
        command.CommandText = "SELECT 1";

        Assert.Equal(1, command.ExecuteScalar());
    }

    [SkippableFact]
    public void DbProviderFactories_RegisterFactory_ResolvesAseClientFactory()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        DbProviderFactories.RegisterFactory("Chiola.Data.AseClient", AseClientFactory.Instance);
        var resolved = DbProviderFactories.GetFactory("Chiola.Data.AseClient");

        Assert.Same(AseClientFactory.Instance, resolved);
    }

    [SkippableFact]
    public void AseConnectionStringBuilder_RoundTripsKnownKeys()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        var builder = new AseConnectionStringBuilder
        {
            Server = TestDatabase.Server,
            Port = TestDatabase.Port,
            Database = TestDatabase.Database,
            Uid = TestDatabase.User,
            Pwd = TestDatabase.Pass,
        };

        using var connection = new AseConnection(builder.ConnectionString);
        connection.Open();

        Assert.Equal(ConnectionState.Open, connection.State);
    }

    [SkippableFact]
    public void AseDataAdapter_Fill_PopulatesDataTableFromRealQuery()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        using var adapter = new AseDataAdapter("SELECT 1 AS one, 'hello' AS greeting", connection);

        var table = new DataTable();
        adapter.Fill(table);

        Assert.Single(table.Rows);
        Assert.Equal(1, table.Rows[0]["one"]);
        Assert.Equal("hello", table.Rows[0]["greeting"]);
    }

    [SkippableFact]
    public void AseDataAdapter_WithCommandBuilder_UpdatesRealTable()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        using (var create = new AseCommand("CREATE TABLE #chiola_adapter_test (id int primary key, name varchar(50))", connection))
            create.ExecuteNonQuery();
        using (var seed = new AseCommand("INSERT INTO #chiola_adapter_test (id, name) VALUES (1, 'original')", connection))
            seed.ExecuteNonQuery();

        using var adapter = new AseDataAdapter("SELECT id, name FROM #chiola_adapter_test", connection);
        using var commandBuilder = new AseCommandBuilder(adapter);

        var table = new DataTable();
        adapter.Fill(table);

        table.Rows[0]["name"] = "updated";
        var affected = adapter.Update(table);

        Assert.Equal(1, affected);

        using var verify = new AseCommand("SELECT name FROM #chiola_adapter_test WHERE id = 1", connection);
        Assert.Equal("updated", verify.ExecuteScalar());
    }
}
