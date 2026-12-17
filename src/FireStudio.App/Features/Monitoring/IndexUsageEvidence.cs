using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace FireStudio.App.Features.Monitoring;

// Which indexes a connection's database has been seen to use, from the plans of statements the user
// checked or a trace captured. Seeing nothing proves nothing: an index missing here is only "not observed".
// shortcut: process-wide and never pruned (a few names per connection, ids are not reused), upgrade if a
// long session ever shows it growing.
internal static partial class IndexUsageEvidence
{
    private static readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, byte>> Seen = new();

    // The compact plan, "PLAN (T INDEX (IX1, IX2))" and "ORDER IX3", and the detailed one, 'Index "IX1" ...'.
    [GeneratedRegex(@"INDEX\s*\(([^)]*)\)|ORDER\s+(""[^""]+""|[^\s()]+)|Index\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Names();

    internal static IReadOnlyList<string> IndexesIn(string? plan)
    {
        if (string.IsNullOrWhiteSpace(plan))
            return [];
        return [.. Names().Matches(plan)
            .SelectMany(match => match.Groups.Cast<Group>().Skip(1).Where(group => group.Success).Select(group => group.Value))
            .SelectMany(text => text.Split(','))
            .Select(name => name.Trim().Trim('"'))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    internal static IReadOnlyList<string> Record(Guid connection, string? plan)
    {
        var found = IndexesIn(plan);
        var set = Seen.GetOrAdd(connection, _ => new(StringComparer.OrdinalIgnoreCase));
        foreach (var name in found)
            set[name] = 0;
        return found;
    }

    internal static bool WasSeen(Guid connection, string index) =>
        Seen.TryGetValue(connection, out var set) && set.ContainsKey(index);

    internal static void Clear(Guid connection) => Seen.TryRemove(connection, out _);
}
