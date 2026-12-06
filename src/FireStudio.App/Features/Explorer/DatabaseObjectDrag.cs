using System.Windows;
using FireStudio.App.Connections;

namespace FireStudio.App.Features.Explorer;

// A table or view being dragged, from the explorer or the query builder's list, within the app: the
// open database it belongs to and its name as stored.
public sealed record DatabaseObjectDrag(ActiveConnection Connection, string Name)
{
    public const string Format = "FireStudio.DatabaseObject";

    public DataObject ToData() => new(Format, this);

    public static DatabaseObjectDrag? From(IDataObject data) =>
        data.GetDataPresent(Format) ? data.GetData(Format) as DatabaseObjectDrag : null;
}
