using System.Data.Common;

namespace Chiola.Data.AseClient;

public sealed class AseClientFactory : DbProviderFactory
{
    public static readonly AseClientFactory Instance = new();

    private AseClientFactory()
    {
    }

    public override DbCommand CreateCommand() => new AseCommand();
    public override DbConnection CreateConnection() => new AseConnection();
    public override DbConnectionStringBuilder CreateConnectionStringBuilder() => new AseConnectionStringBuilder();
    public override DbParameter CreateParameter() => new AseParameter();
    public override DbCommandBuilder CreateCommandBuilder() => new AseCommandBuilder();
    public override DbDataAdapter CreateDataAdapter() => new AseDataAdapter();
}
