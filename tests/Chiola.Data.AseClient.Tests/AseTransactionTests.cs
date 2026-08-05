using System.Data;
using Chiola.TestSupport;

namespace Chiola.Data.AseClient.Tests;

[Collection("AseServer")]
public class AseTransactionTests
{
    private static AseConnection OpenConnection()
    {
        var connection = new AseConnection(TestDatabase.BuildAseConnectionString());
        connection.Open();
        return connection;
    }

    [SkippableFact]
    public void Commit_PersistsChanges()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        Execute(connection, "CREATE TABLE #chiola_tran_commit (id int)");

        using (var transaction = connection.BeginTransaction())
        {
            using var insert = new AseCommand("INSERT INTO #chiola_tran_commit (id) VALUES (1)", connection) { Transaction = transaction };
            insert.ExecuteNonQuery();
            transaction.Commit();
        }

        Assert.Equal(1, (int)ExecuteScalar(connection, "SELECT COUNT(*) FROM #chiola_tran_commit"));
    }

    [SkippableFact]
    public void Rollback_DiscardsChanges()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        Execute(connection, "CREATE TABLE #chiola_tran_rollback (id int)");

        using (var transaction = connection.BeginTransaction())
        {
            using var insert = new AseCommand("INSERT INTO #chiola_tran_rollback (id) VALUES (1)", connection) { Transaction = transaction };
            insert.ExecuteNonQuery();
            transaction.Rollback();
        }

        Assert.Equal(0, (int)ExecuteScalar(connection, "SELECT COUNT(*) FROM #chiola_tran_rollback"));
    }

    [SkippableFact]
    public void Dispose_WithoutCommitOrRollback_RollsBackImplicitly()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        Execute(connection, "CREATE TABLE #chiola_tran_dispose (id int)");

        using (var transaction = connection.BeginTransaction())
        {
            using var insert = new AseCommand("INSERT INTO #chiola_tran_dispose (id) VALUES (1)", connection) { Transaction = transaction };
            insert.ExecuteNonQuery();
            // Sin Commit() ni Rollback() explícito — Dispose() debe revertir.
        }

        Assert.Equal(0, (int)ExecuteScalar(connection, "SELECT COUNT(*) FROM #chiola_tran_dispose"));
    }

    [SkippableFact]
    public void BeginTransaction_WhileOneAlreadyActive_Throws()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        Assert.Throws<InvalidOperationException>(() => connection.BeginTransaction());
    }

    private static void Execute(AseConnection connection, string sql)
    {
        using var command = new AseCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    private static object ExecuteScalar(AseConnection connection, string sql)
    {
        using var command = new AseCommand(sql, connection);
        return command.ExecuteScalar()!;
    }
}
