using System.Data;
using Chiola.TestSupport;

namespace Chiola.Data.AseClient.Tests;

[Collection("AseServer")]
public class StoredProcedureTests
{
    private static AseConnection OpenConnection()
    {
        var connection = new AseConnection(TestDatabase.BuildAseConnectionString());
        connection.Open();
        return connection;
    }

    private static void Execute(AseConnection connection, string sql)
    {
        using var command = new AseCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    [SkippableFact]
    public void ExecuteNonQuery_StoredProcedureWithOutputParameter_AssignsValueBack()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();

        // DROP PROCEDURE falla si no existe — se ignora ese error puntual antes de crear de nuevo.
        try { Execute(connection, "DROP PROCEDURE chiola_test_double"); } catch (AseException) { }
        Execute(connection, "CREATE PROCEDURE chiola_test_double @in int, @out int OUTPUT AS SELECT @out = @in * 2");

        using var command = new AseCommand("chiola_test_double", connection) { CommandType = CommandType.StoredProcedure };
        command.Parameters.Add("@in", 21);
        var outParam = command.Parameters.Add("@out", AseDbType.Int);
        outParam.Direction = ParameterDirection.Output;

        command.ExecuteNonQuery();

        Assert.Equal(42, outParam.Value);

        Execute(connection, "DROP PROCEDURE chiola_test_double");
    }

    [SkippableFact]
    public void ExecuteNonQuery_StoredProcedureWithReturnValue_AssignsValueBack()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();

        try { Execute(connection, "DROP PROCEDURE chiola_test_retval"); } catch (AseException) { }
        Execute(connection, "CREATE PROCEDURE chiola_test_retval AS RETURN 7");

        using var command = new AseCommand("chiola_test_retval", connection) { CommandType = CommandType.StoredProcedure };
        var retval = command.Parameters.Add("@ReturnValue", AseDbType.Int);
        retval.Direction = ParameterDirection.ReturnValue;

        command.ExecuteNonQuery();

        Assert.Equal(7, retval.Value);

        Execute(connection, "DROP PROCEDURE chiola_test_retval");
    }
}
