using Chiola.TestSupport;
using Chiola.Tds;

namespace Chiola.Tds.Tests;

[Collection("AseServer")]
public class QueryTests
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
    public async Task ExecuteAsync_SelectIntLiteral_ReturnsInt()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());

        TdsRowSetStarted? rowSet = null;
        var rows = new List<TdsRow>();
        TdsDone? done = null;

        await foreach (var evt in connection.ExecuteAsync("SELECT 1"))
        {
            switch (evt)
            {
                case TdsRowSetStarted rs: rowSet = rs; break;
                case TdsRow row: rows.Add(row); break;
                case TdsDone d: done = d; break;
                case TdsMessage msg when msg.IsError: Assert.Fail($"Error inesperado del servidor: {msg.Text}"); break;
            }
        }

        Assert.NotNull(rowSet);
        Assert.Single(rowSet!.Columns);
        Assert.Equal(typeof(int), rowSet.Columns[0].ClrType);

        Assert.Single(rows);
        Assert.Equal(1, rows[0].Values[0]);

        Assert.NotNull(done);
        Assert.Equal(1, done!.RowCount);
    }

    [SkippableFact]
    public async Task ExecuteAsync_SelectStringLiteral_ReturnsString()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());

        var rows = new List<TdsRow>();
        await foreach (var evt in connection.ExecuteAsync("SELECT 'hello'"))
        {
            if (evt is TdsRow row) rows.Add(row);
        }

        Assert.Single(rows);
        Assert.Equal("hello", rows[0].Values[0]);
    }

    [SkippableFact]
    public async Task ExecuteAsync_AtAtVersion_Succeeds()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());

        var rows = new List<TdsRow>();
        await foreach (var evt in connection.ExecuteAsync("SELECT @@version"))
        {
            if (evt is TdsRow row) rows.Add(row);
        }

        Assert.Single(rows);
        var version = Assert.IsType<string>(rows[0].Values[0]);
        Assert.Contains("Adaptive Server", version, StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public async Task ExecuteAsync_MultipleColumnsOfDifferentTypes_AllDecodeCorrectly()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());

        var rows = new List<TdsRow>();
        await foreach (var evt in connection.ExecuteAsync("SELECT 1, 'hello', 3.5"))
        {
            if (evt is TdsRow row) rows.Add(row);
        }

        Assert.Single(rows);
        Assert.Equal(1, rows[0].Values[0]);
        Assert.Equal("hello", rows[0].Values[1]);
        Assert.Equal(3.5m, rows[0].Values[2]);
    }

    [SkippableFact]
    public async Task ExecuteAsync_SameConnection_CanRunMultipleQueriesSequentially()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());

        for (var i = 1; i <= 3; i++)
        {
            var rows = new List<TdsRow>();
            await foreach (var evt in connection.ExecuteAsync($"SELECT {i}"))
            {
                if (evt is TdsRow row) rows.Add(row);
            }

            Assert.Single(rows);
            Assert.Equal(i, rows[0].Values[0]);
        }
    }
}
