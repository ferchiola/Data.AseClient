using System.Data;
using Chiola.TestSupport;

namespace Chiola.Data.AseClient.Tests;

[Collection("AseServer")]
public class AseConnectionTests
{
    [SkippableFact]
    public void Open_WithValidConnectionString_SetsStateOpen()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = new AseConnection(TestDatabase.BuildAseConnectionString());

        Assert.Equal(ConnectionState.Closed, connection.State);
        connection.Open();
        Assert.Equal(ConnectionState.Open, connection.State);
        Assert.Equal("master", connection.Database);
    }

    [SkippableFact]
    public void Close_AfterOpen_SetsStateClosed()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = new AseConnection(TestDatabase.BuildAseConnectionString());
        connection.Open();

        connection.Close();

        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [SkippableFact]
    public void Open_Twice_Throws()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = new AseConnection(TestDatabase.BuildAseConnectionString());
        connection.Open();

        Assert.Throws<InvalidOperationException>(() => connection.Open());
    }

    [SkippableFact]
    public void OpenCloseCycle_Repeated5Times_AllSucceed()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        for (var i = 0; i < 5; i++)
        {
            using var connection = new AseConnection(TestDatabase.BuildAseConnectionString());
            connection.Open();
            Assert.Equal(ConnectionState.Open, connection.State);
        }
    }

    [SkippableFact]
    public void ClearPool_And_ClearAllPools_DoNotThrow()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = new AseConnection(TestDatabase.BuildAseConnectionString());
        connection.Open();

        AseConnection.ClearPool(connection);
        AseConnection.ClearAllPools();
    }
}
