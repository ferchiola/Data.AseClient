using Chiola.TestSupport;

namespace Chiola.Data.AseClient.Tests;

[Collection("AseServer")]
public class AseCommandTests
{
    private static AseConnection OpenConnection()
    {
        var connection = new AseConnection(TestDatabase.BuildAseConnectionString());
        connection.Open();
        return connection;
    }

    [SkippableFact]
    public void ExecuteReader_SimpleSelect_ReturnsExpectedRow()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        using var command = new AseCommand("SELECT 1, 'hello'", connection);

        using var reader = command.ExecuteReader();

        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.Equal("hello", reader.GetString(1));
        Assert.False(reader.Read());
    }

    [SkippableFact]
    public void ExecuteNonQuery_CreateInsertTempTable_ReportsAffectedRows()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();

        Execute(connection, "CREATE TABLE #chiola_nonquery_test (id int)");
        var affected = ExecuteNonQuery(connection, "INSERT INTO #chiola_nonquery_test (id) VALUES (1)");

        Assert.Equal(1, affected);
    }

    [SkippableFact]
    public void ExecuteScalar_ReturnsFirstColumnOfFirstRow()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        using var command = new AseCommand("SELECT 42", connection);

        var result = command.ExecuteScalar();

        Assert.Equal(42, result);
    }

    [SkippableFact]
    public void ExecuteReader_WithParameter_SubstitutesLiteralSafely()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        using var command = new AseCommand("SELECT @name", connection);
        command.Parameters.Add("@name", "O'Brien"); // comilla simple a propósito — prueba el escapado

        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("O'Brien", reader.GetString(0));
    }

    [SkippableFact]
    public void ExecuteReader_WithParameter_DoesNotAllowSqlInjectionViaValue()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        using var command = new AseCommand("SELECT @name", connection);
        // Un intento de injection en el VALOR de un parámetro debe viajar como dato, no como SQL.
        command.Parameters.Add("@name", "'; SELECT 1; --");

        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("'; SELECT 1; --", reader.GetString(0));
        Assert.False(reader.NextResult()); // si hubiera inyección, este SELECT extra generaría un segundo result set
    }

    [SkippableFact]
    public void ExecuteReader_ErrorFromServer_ThrowsAseException()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        using var command = new AseCommand("SELECT * FROM chiola_no_existe", connection);

        Assert.Throws<AseException>(() => command.ExecuteReader());
    }

    private static void Execute(AseConnection connection, string sql)
    {
        using var command = new AseCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    private static int ExecuteNonQuery(AseConnection connection, string sql)
    {
        using var command = new AseCommand(sql, connection);
        return command.ExecuteNonQuery();
    }
}
