using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FireStudio.App.Features.Monitoring;

public sealed record PhysicalTable(string Name, long Records, long Versions, long MaxVersions, long Fragments,
    long DataPages, long AverageFill);

public sealed record PhysicalIndex(string Table, string Name, long Depth, long LeafBuckets, long Nodes,
    long Duplicates, long MaxDuplicates, double ClusteringRatio);

// Reads the text gstat prints (the Services Manager's database statistics): one block per table, with
// its indexes after it. Numbers it cannot find stay 0; the raw text is shown beside the parsed rows.
internal static partial class GstatReport
{
    [GeneratedRegex(@"^(\S.*?) \((\d+)\)\s*$")]
    private static partial Regex TableHeader();

    [GeneratedRegex(@"^\s+Index (.+) \((\d+)\)\s*$")]
    private static partial Regex IndexHeader();

    internal static (IReadOnlyList<PhysicalTable> Tables, IReadOnlyList<PhysicalIndex> Indexes) Parse(IEnumerable<string> lines)
    {
        var tables = new List<PhysicalTable>();
        var indexes = new List<PhysicalIndex>();
        string? table = null, index = null;
        var body = new StringBuilder();

        void Flush()
        {
            var text = body.ToString();
            body.Clear();
            if (index is not null && table is not null)
                indexes.Add(new PhysicalIndex(table, index, Number(text, @"depth: (\d+)"), Number(text, @"leaf buckets: (\d+)"),
                    Number(text, @"nodes: (\d+)"), Number(text, @"total dup: (\d+)"), Number(text, @"max dup: (\d+)"),
                    Ratio(text, @"Clustering factor: \d+, ratio: ([\d.]+)")));
            else if (table is not null)
                tables.Add(new PhysicalTable(table, Number(text, @"total records: (\d+)"), Number(text, @"total versions: (\d+)"),
                    Number(text, @"max versions: (\d+)"), Number(text, @"total fragments: (\d+)"),
                    Number(text, @"Data pages: (\d+)"), Number(text, @"average fill: (\d+)%")));
        }

        foreach (var line in lines)
        {
            if (IndexHeader().Match(line) is { Success: true } indexMatch)
            {
                Flush();
                index = indexMatch.Groups[1].Value;
            }
            else if (line.Length > 0 && !char.IsWhiteSpace(line[0]) && TableHeader().Match(line) is { Success: true } tableMatch)
            {
                Flush();
                table = tableMatch.Groups[1].Value;
                index = null;
            }
            else if (table is not null)
                body.AppendLine(line);
        }
        Flush();
        return (tables, indexes);
    }

    private static long Number(string text, string pattern) =>
        Regex.Match(text, pattern) is { Success: true } match
            ? long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;

    private static double Ratio(string text, string pattern) =>
        Regex.Match(text, pattern) is { Success: true } match
            ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
}
