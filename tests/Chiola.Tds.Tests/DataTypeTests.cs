using Chiola.TestSupport;
using Chiola.Tds;

namespace Chiola.Tds.Tests;

[Collection("AseServer")]
public class DataTypeTests
{
    private static TdsConnectionOptions BuildOptions() => new()
    {
        Host = TestDatabase.Server,
        Port = TestDatabase.Port,
        Database = TestDatabase.Database,
        Username = TestDatabase.User,
        Password = TestDatabase.Pass,
    };

    private static async Task<object?> SelectSingleValueAsync(TdsConnection connection, string sql)
    {
        object? value = null;
        var seen = false;
        await foreach (var evt in connection.ExecuteAsync(sql))
        {
            if (evt is TdsRow row)
            {
                value = row.Values[0];
                seen = true;
            }
        }

        Assert.True(seen, $"La query '{sql}' no devolvió ninguna fila.");
        return value;
    }

    [SkippableTheory]
    [InlineData("SELECT CAST(5 AS TINYINT)", (byte)5)]
    [InlineData("SELECT CAST(5 AS SMALLINT)", (short)5)]
    [InlineData("SELECT CAST(-5 AS INT)", -5)]
    [InlineData("SELECT CAST(1 AS BIT)", true)]
    [InlineData("SELECT CAST(0 AS BIT)", false)]
    public async Task ExecuteAsync_IntegerAndBitTypes_DecodeCorrectly(string sql, object expected)
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());
        var value = await SelectSingleValueAsync(connection, sql);

        Assert.Equal(expected, value);
    }

    [SkippableFact]
    public async Task ExecuteAsync_Real_DecodesAsFloat()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());
        var value = await SelectSingleValueAsync(connection, "SELECT CAST(1.5 AS REAL)");

        Assert.Equal(1.5f, Assert.IsType<float>(value));
    }

    [SkippableFact]
    public async Task ExecuteAsync_SmallMoney_DecodesAsDecimal()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());
        var value = await SelectSingleValueAsync(connection, "SELECT CAST(19.99 AS SMALLMONEY)");

        Assert.Equal(19.99m, Assert.IsType<decimal>(value));
    }

    [SkippableFact]
    public async Task ExecuteAsync_SmallDateTime_DecodesCorrectly()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());
        var value = await SelectSingleValueAsync(connection, "SELECT CAST('2026-01-15 10:30:00' AS SMALLDATETIME)");

        var dateTime = Assert.IsType<DateTime>(value);
        Assert.Equal(new DateTime(2026, 1, 15, 10, 30, 0), dateTime);
    }

    [SkippableTheory]
    [InlineData("SELECT CAST('x' AS CHAR(1))", "x")]
    [InlineData("SELECT CAST('hello' AS VARCHAR(10))", "hello")]
    public async Task ExecuteAsync_CharAndVarChar_DecodeCorrectly(string sql, string expected)
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());
        var value = await SelectSingleValueAsync(connection, sql);

        Assert.Equal(expected, value);
    }

    [SkippableTheory]
    [InlineData("SELECT CAST(0x0102 AS BINARY(2))")]
    [InlineData("SELECT CAST(0x0102 AS VARBINARY(2))")]
    public async Task ExecuteAsync_BinaryAndVarBinary_DecodeCorrectly(string sql)
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());
        var value = await SelectSingleValueAsync(connection, sql);

        var bytes = Assert.IsType<byte[]>(value);
        Assert.Equal(new byte[] { 0x01, 0x02 }, bytes);
    }

    [SkippableFact]
    public async Task ExecuteAsync_NegativeDecimal_DecodesWithCorrectSign()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());
        var value = await SelectSingleValueAsync(connection, "SELECT CAST(-3.5 AS DECIMAL(5,1))");

        Assert.Equal(-3.5m, Assert.IsType<decimal>(value));
    }

    [SkippableFact]
    public async Task ExecuteAsync_SelectNull_ReturnsClrNull()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());
        var value = await SelectSingleValueAsync(connection, "SELECT NULL");

        Assert.Null(value);
    }

    [SkippableFact]
    public async Task ExecuteAsync_BigInt_DecodesAsDecimal()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        await using var connection = await TdsConnection.ConnectAsync(BuildOptions());
        var value = await SelectSingleValueAsync(connection, "SELECT CAST(5 AS BIGINT)");

        // ASE representa BIGINT como DECIMAL(20,0) a nivel wire en esta instancia — ver protocol-notes.md.
        Assert.Equal(5m, Assert.IsType<decimal>(value));
    }
}
