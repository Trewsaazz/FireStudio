using System.Globalization;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.TableData;

public sealed record ForeignKeyTarget(
    string Label,
    string TargetTable,
    string Filter,
    bool IsOutgoing,
    string ConstraintName);

/// <summary>
/// Builds outgoing ("go to referenced row") and incoming ("referencing rows") navigation targets for a grid row.
/// </summary>
public static class ForeignKeyNavigation
{
    public static IReadOnlyList<ForeignKeyTarget> GetOutgoingTargets(
        TableRow row,
        int columnIndex,
        IReadOnlyList<ResultColumn> columns,
        IReadOnlyList<OutlineForeignKey> outgoingForeignKeys)
    {
        if (columnIndex < 0 || columnIndex >= columns.Count || outgoingForeignKeys.Count == 0)
            return [];

        var clickedColumn = columns[columnIndex].Name;
        var results = new List<ForeignKeyTarget>();

        foreach (var fk in outgoingForeignKeys)
        {
            if (fk.Columns.Count == 0 || fk.Columns.Count != fk.ReferencedColumns.Count)
                continue;
            if (!fk.Columns.Contains(clickedColumn, StringComparer.Ordinal))
                continue;

            var clauses = new List<string>(fk.Columns.Count);
            var summaryParts = new List<string>(fk.Columns.Count);
            var valid = true;

            for (var i = 0; i < fk.Columns.Count; i++)
            {
                var idx = FindColumnIndex(columns, fk.Columns[i]);
                if (idx < 0 || columns[idx].Kind == ResultColumnKind.Unknown || row[idx] is not { } value)
                {
                    valid = false;
                    break;
                }

                var targetCol = fk.ReferencedColumns[i];
                clauses.Add($"{TableQuery.Quote(targetCol)} = {ResultExport.Literal(value, columns[idx].Kind)}");
                summaryParts.Add($"{targetCol} = {ValueFormatter.Format(value)}");
            }

            if (!valid)
                continue;

            var label = string.Format(
                CultureInfo.CurrentCulture,
                Strings.TableData_GoToReferencedRow,
                fk.ReferencedTable,
                string.Join(", ", summaryParts));
            results.Add(new ForeignKeyTarget(label, fk.ReferencedTable, string.Join(" and ", clauses), IsOutgoing: true, fk.Name));
        }

        return results;
    }

    public static IReadOnlyList<ForeignKeyTarget> GetIncomingTargets(
        TableRow row,
        IReadOnlyList<ResultColumn> columns,
        IReadOnlyList<OutlineForeignKey> incomingForeignKeys)
    {
        if (row.IsNew || incomingForeignKeys.Count == 0)
            return [];

        var results = new List<ForeignKeyTarget>();

        foreach (var fk in incomingForeignKeys)
        {
            if (fk.Columns.Count == 0 || fk.Columns.Count != fk.ReferencedColumns.Count)
                continue;

            var clauses = new List<string>(fk.Columns.Count);
            var valid = true;

            for (var i = 0; i < fk.Columns.Count; i++)
            {
                var idx = FindColumnIndex(columns, fk.ReferencedColumns[i]);
                if (idx < 0 || columns[idx].Kind == ResultColumnKind.Unknown || row[idx] is not { } value)
                {
                    valid = false;
                    break;
                }

                clauses.Add($"{TableQuery.Quote(fk.Columns[i])} = {ResultExport.Literal(value, columns[idx].Kind)}");
            }

            if (!valid)
                continue;

            var label = $"{fk.Table} ({string.Join(", ", fk.Columns)})";
            results.Add(new ForeignKeyTarget(label, fk.Table, string.Join(" and ", clauses), IsOutgoing: false, fk.Name));
        }

        return results
            .OrderBy(t => t.TargetTable, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int FindColumnIndex(IReadOnlyList<ResultColumn> columns, string name)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (string.Equals(columns[i].Name, name, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }
}
