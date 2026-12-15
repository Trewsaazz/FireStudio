using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Features.DatabaseDesigner;

public sealed record DiagramColumn(string Name, string DataType, bool IsPrimary, bool IsForeign);

public sealed partial class DiagramTable : ObservableObject
{
    internal const double Width = 252;
    internal const double HeaderHeight = 38;
    internal const double RowHeight = 24;
    internal const int PreviewLimit = 8;

    internal DiagramTable(OutlineRelation relation, HashSet<string> foreignColumns)
    {
        Name = relation.Name;
        PrimaryKey = relation.PrimaryKey;
        Columns = relation.Columns.Select(column => new DiagramColumn(
            column.Name, column.DataType, PrimaryKey.Contains(column.Name), foreignColumns.Contains(column.Name))).ToArray();
        Preview = Columns.Take(PreviewLimit).ToArray();
    }

    public string Name { get; }
    public IReadOnlyList<string> PrimaryKey { get; }
    public IReadOnlyList<DiagramColumn> Columns { get; }
    public IReadOnlyList<DiagramColumn> Preview { get; }
    public int HiddenColumnCount => Columns.Count - Preview.Count;
    public bool HasHiddenColumns => HiddenColumnCount > 0;
    internal double Height => HeaderHeight + (Preview.Count + (HasHiddenColumns ? 1 : 0)) * RowHeight + 8;

    [ObservableProperty]
    public partial double X { get; set; }
    [ObservableProperty]
    public partial double Y { get; set; }
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    internal double AnchorY(string column)
    {
        for (var index = 0; index < Preview.Count; index++)
            if (Preview[index].Name == column)
                return Y + HeaderHeight + (index + 0.5) * RowHeight;
        return HasHiddenColumns ? Y + HeaderHeight + (Preview.Count + 0.5) * RowHeight : Y + HeaderHeight / 2;
    }
}

public sealed record DiagramRelationship(DiagramTable Source, DiagramTable Target, OutlineForeignKey Key)
{
    public string Name => Key.Name;
    public string Mapping => string.Join(", ", Key.Columns.Zip(Key.ReferencedColumns, (a, b) => $"{a} → {b}"));

    internal (Point Start, Point Control1, Point Control2, Point End) Curve()
    {
        var y1 = Source.AnchorY(Key.Columns.FirstOrDefault() ?? "");
        var y2 = Target.AnchorY(Key.ReferencedColumns.FirstOrDefault() ?? "");
        var sourceRight = Source.X + DiagramTable.Width;
        var targetRight = Target.X + DiagramTable.Width;
        if (ReferenceEquals(Source, Target))
        {
            // The loop stays visible when both ends are on the same row.
            if (Math.Abs(y1 - y2) < 4)
                y2 -= 9;
            return (new Point(sourceRight, y1), new Point(sourceRight + 55, y1 + 28),
                new Point(sourceRight + 55, y2 - 28), new Point(sourceRight, y2));
        }

        if (sourceRight + 12 < Target.X)
            return Facing(sourceRight, y1, Target.X, y2, 1);
        if (targetRight + 12 < Source.X)
            return Facing(Source.X, y1, targetRight, y2, -1);

        var lane = Math.Max(sourceRight, targetRight) + 52;
        return (new Point(sourceRight, y1), new Point(lane, y1),
            new Point(lane, y2), new Point(targetRight, y2));
    }

    private static (Point, Point, Point, Point) Facing(double x1, double y1, double x2, double y2, int direction)
    {
        var lead = direction * Math.Max(24, Math.Abs(x2 - x1) / 2);
        return (new Point(x1, y1), new Point(x1 + lead, y1), new Point(x2 - lead, y2), new Point(x2, y2));
    }
}

public sealed class SchemaDiagram
{
    private const double Margin = 44;
    private const double HorizontalGap = 117;
    private const double VerticalGap = 68;

    public SchemaDiagram(SchemaOutline outline)
    {
        var keys = outline.ForeignKeys.ToLookup(key => key.Table, StringComparer.Ordinal);
        Tables = outline.Relations.Where(relation => !relation.IsSystem && !relation.IsView)
            .OrderBy(relation => relation.Name, StringComparer.Ordinal)
            .Select(relation => new DiagramTable(relation, keys[relation.Name].SelectMany(key => key.Columns)
                .ToHashSet(StringComparer.Ordinal))).ToArray();
        var byName = Tables.ToDictionary(table => table.Name, StringComparer.Ordinal);
        Relationships = outline.ForeignKeys
            .Where(key => byName.ContainsKey(key.Table) && byName.ContainsKey(key.ReferencedTable))
            .Select(key => new DiagramRelationship(byName[key.Table], byName[key.ReferencedTable], key)).ToArray();
        Arrange();
    }

    public IReadOnlyList<DiagramTable> Tables { get; }
    public IReadOnlyList<DiagramRelationship> Relationships { get; }

    internal void Arrange()
    {
        var neighbors = Relationships.Where(edge => edge.Source != edge.Target)
            .SelectMany(edge => new[] { (From: edge.Source, To: edge.Target), (From: edge.Target, To: edge.Source) })
            .ToLookup(pair => pair.From, pair => pair.To);
        var remaining = Tables.ToHashSet();
        var isolated = new List<DiagramTable>();
        double top = Margin;
        foreach (var root in Tables.OrderByDescending(table => neighbors[table].Count()))
        {
            if (!remaining.Remove(root))
                continue;
            if (!neighbors[root].Any())
            {
                isolated.Add(root);
                continue;
            }

            List<DiagramTable[]> levels = [[root]];
            for (var depth = 0; depth < levels.Count; depth++)
            {
                var next = levels[depth].SelectMany(table => neighbors[table]).Where(remaining.Remove).ToArray();
                if (next.Length > 0)
                    levels.Add(next);
            }

            foreach (var band in levels.Chunk(5))
            {
                var height = band.Max(ColumnHeight);
                for (var column = 0; column < band.Length; column++)
                {
                    var y = top + (height - ColumnHeight(band[column])) / 2;
                    foreach (var table in band[column])
                    {
                        table.X = Margin + column * (DiagramTable.Width + HorizontalGap);
                        table.Y = y;
                        y += table.Height + VerticalGap;
                    }
                }
                top += height + VerticalGap;
            }
        }

        foreach (var row in isolated.Chunk(Math.Clamp((int)Math.Ceiling(Math.Sqrt(Tables.Count)), 1, 5)))
        {
            for (var index = 0; index < row.Length; index++)
            {
                row[index].X = Margin + index * (DiagramTable.Width + HorizontalGap);
                row[index].Y = top;
            }
            top += row.Max(table => table.Height) + VerticalGap;
        }
    }

    private static double ColumnHeight(IReadOnlyCollection<DiagramTable> column) =>
        column.Sum(table => table.Height) + (column.Count - 1) * VerticalGap;

    internal Size Extent()
    {
        if (Tables.Count == 0)
            return new Size(640, 420);
        return new Size(Math.Max(640, Tables.Max(table => table.X) + DiagramTable.Width + 90),
            Math.Max(420, Tables.Max(table => table.Y + table.Height) + Margin));
    }

    internal static string? AddForeignKey(DiagramTable source, DiagramTable target, string name,
        IReadOnlyList<string?> sourceColumns)
    {
        var storedName = Ddl.StoredName(name);
        if (storedName.Length == 0 || target.PrimaryKey.Count == 0 ||
            sourceColumns.Count != target.PrimaryKey.Count || sourceColumns.Any(column => column is null) ||
            sourceColumns.Distinct(StringComparer.Ordinal).Count() != sourceColumns.Count ||
            sourceColumns.Any(column => !source.Columns.Any(item => item.Name == column)))
            return null;

        var from = string.Join(", ", sourceColumns.Select(column => Ddl.Quote(column!)));
        var to = string.Join(", ", target.PrimaryKey.Select(Ddl.Quote));
        return $"alter table {Ddl.Quote(source.Name)} add constraint {Ddl.Quote(storedName)} " +
            $"foreign key ({from}) references {Ddl.Quote(target.Name)} ({to})";
    }
}
