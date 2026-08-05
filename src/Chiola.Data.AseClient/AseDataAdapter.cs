using System.Data;
using System.Data.Common;

namespace Chiola.Data.AseClient;

public sealed class AseDataAdapter : DbDataAdapter
{
    public AseDataAdapter()
    {
    }

    public AseDataAdapter(AseCommand selectCommand)
    {
        SelectCommand = selectCommand;
    }

    public AseDataAdapter(string selectCommandText, AseConnection connection)
    {
        SelectCommand = new AseCommand(selectCommandText, connection);
    }

    public new AseCommand? SelectCommand
    {
        get => (AseCommand?)base.SelectCommand;
        set => base.SelectCommand = value;
    }

    public new AseCommand? InsertCommand
    {
        get => (AseCommand?)base.InsertCommand;
        set => base.InsertCommand = value;
    }

    public new AseCommand? UpdateCommand
    {
        get => (AseCommand?)base.UpdateCommand;
        set => base.UpdateCommand = value;
    }

    public new AseCommand? DeleteCommand
    {
        get => (AseCommand?)base.DeleteCommand;
        set => base.DeleteCommand = value;
    }

    public event EventHandler<RowUpdatingEventArgs>? RowUpdating;
    public event EventHandler<RowUpdatedEventArgs>? RowUpdated;

    protected override RowUpdatingEventArgs CreateRowUpdatingEvent(DataRow dataRow, IDbCommand? command, StatementType statementType, DataTableMapping tableMapping) =>
        new(dataRow, command, statementType, tableMapping);

    protected override RowUpdatedEventArgs CreateRowUpdatedEvent(DataRow dataRow, IDbCommand? command, StatementType statementType, DataTableMapping tableMapping) =>
        new(dataRow, command, statementType, tableMapping);

    protected override void OnRowUpdating(RowUpdatingEventArgs value) => RowUpdating?.Invoke(this, value);
    protected override void OnRowUpdated(RowUpdatedEventArgs value) => RowUpdated?.Invoke(this, value);
}
