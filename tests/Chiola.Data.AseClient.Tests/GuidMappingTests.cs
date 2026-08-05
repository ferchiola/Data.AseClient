using Chiola.TestSupport;

namespace Chiola.Data.AseClient.Tests;

[Collection("AseServer")]
public class GuidMappingTests
{
    private static AseConnection OpenConnection()
    {
        var connection = new AseConnection(TestDatabase.BuildAseConnectionString());
        connection.Open();
        return connection;
    }

    /// <summary>
    /// AseDbType.Guid explícito hace roundtrip Guid&lt;-&gt;binary(16) — mapeo opt-in, nunca automático
    /// (ver docs/protocol-notes.md, "Mapeos no nativos conocidos": ASE no tiene UUID nativo).
    /// </summary>
    [SkippableFact]
    public void Parameter_WithExplicitGuidType_RoundTripsThroughBinary16()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        var guid = Guid.NewGuid();

        using var connection = OpenConnection();
        using var command = new AseCommand("SELECT @g", connection);
        command.Parameters.Add("@g", AseDbType.Guid).Value = guid;

        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());

        var bytes = (byte[])reader.GetValue(0);
        Assert.Equal(16, bytes.Length);
        Assert.Equal(guid, reader.GetGuid(0)); // pedido explícito de GetGuid — es el mapeo intencional, no automático
    }

    /// <summary>
    /// Una columna binary(16) que NO se pidió como Guid explícitamente sigue siendo byte[] plano —
    /// confirma que el mapeo nunca es automático/silencioso.
    /// </summary>
    [SkippableFact]
    public void Column_Binary16_WithoutExplicitGuidRequest_StaysAsByteArray()
    {
        Skip.If(TestDatabase.UnavailableReason is not null, TestDatabase.UnavailableReason);

        using var connection = OpenConnection();
        using var command = new AseCommand("SELECT CAST(0x0102030405060708090A0B0C0D0E0F10 AS BINARY(16))", connection);

        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());

        Assert.IsType<byte[]>(reader.GetValue(0));
        // GetGuid sigue funcionando SI el consumidor lo pide a propósito (por eso no es "automático" a nivel GetValue).
        Assert.Equal(new Guid(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }), reader.GetGuid(0));
    }
}
