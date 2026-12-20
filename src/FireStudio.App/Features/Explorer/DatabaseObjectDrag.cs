using System.Windows;
using FireStudio.App.Connections;

namespace FireStudio.App.Features.Explorer;

// A table or view being dragged, from the explorer or the query builder's list, within the app: the
// open database it belongs to and its name as stored.
public sealed record DatabaseObjectDrag(ActiveConnection Connection, string Name)
{
    public const string Format = "FireStudio.DatabaseObject";
    public const string IdentifierFormat = "FireStudio.SqlIdentifier";

    public DataObject ToData() => new(Format, this);

    public static DataObject CreateIdentifierData(string identifier, DatabaseObjectDrag? tableDrag = null)
    {
        var data = new DataObject();
        data.SetData(IdentifierFormat, identifier);
        if (tableDrag is not null)
            data.SetData(Format, tableDrag);
        return data;
    }

    public static DatabaseObjectDrag? From(IDataObject data) =>
        data.GetDataPresent(Format) ? data.GetData(Format) as DatabaseObjectDrag : null;

    public static string? ExtractIdentifier(IDataObject data)
    {
        if (data.GetDataPresent(IdentifierFormat) && data.GetData(IdentifierFormat) is string id && !string.IsNullOrWhiteSpace(id))
            return id;
        return From(data)?.Name;
    }
}
