using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

public enum TextDiffKind
{
    Unchanged,
    Added,
    Removed,
}

public sealed record TextDiffLine(
    int? LeftLine,
    int? RightLine,
    TextDiffKind Kind,
    string Prefix,
    string Text)
{
    public string LeftLineText => LeftLine?.ToString() ?? string.Empty;

    public string RightLineText => RightLine?.ToString() ?? string.Empty;

    public bool IsAdded => Kind == TextDiffKind.Added;

    public bool IsRemoved => Kind == TextDiffKind.Removed;
}

public static class TextLineDiff
{
    private const long MaxMatrixCells = 2_000_000;

    public static IReadOnlyList<TextDiffLine> Compare(string? leftText, string? rightText)
    {
        var left = SplitLines(leftText);
        var right = SplitLines(rightText);

        var prefix = 0;
        while (prefix < left.Length && prefix < right.Length && string.Equals(left[prefix], right[prefix], StringComparison.Ordinal))
            prefix++;

        var suffix = 0;
        while (suffix < left.Length - prefix
            && suffix < right.Length - prefix
            && string.Equals(left[left.Length - 1 - suffix], right[right.Length - 1 - suffix], StringComparison.Ordinal))
        {
            suffix++;
        }

        var result = new List<TextDiffLine>(Math.Max(left.Length, right.Length) + 8);
        for (var i = 0; i < prefix; i++)
            result.Add(new TextDiffLine(i + 1, i + 1, TextDiffKind.Unchanged, " ", left[i]));

        var midLeftLen = left.Length - prefix - suffix;
        var midRightLen = right.Length - prefix - suffix;
        if (midLeftLen > 0 || midRightLen > 0)
        {
            if ((long)midLeftLen * midRightLen <= MaxMatrixCells && midLeftLen > 0 && midRightLen > 0)
            {
                AppendLcsDiff(result, left, right, prefix, midLeftLen, midRightLen);
            }
            else
            {
                for (var i = 0; i < midLeftLen; i++)
                    result.Add(new TextDiffLine(prefix + i + 1, null, TextDiffKind.Removed, "-", left[prefix + i]));
                for (var j = 0; j < midRightLen; j++)
                    result.Add(new TextDiffLine(null, prefix + j + 1, TextDiffKind.Added, "+", right[prefix + j]));
            }
        }

        for (var i = 0; i < suffix; i++)
        {
            var leftIdx = left.Length - suffix + i;
            var rightIdx = right.Length - suffix + i;
            result.Add(new TextDiffLine(leftIdx + 1, rightIdx + 1, TextDiffKind.Unchanged, " ", left[leftIdx]));
        }

        return result;
    }

    public static (int Added, int Removed, int Unchanged) Summarize(IReadOnlyList<TextDiffLine> lines)
    {
        var added = 0;
        var removed = 0;
        var unchanged = 0;
        foreach (var line in lines)
        {
            switch (line.Kind)
            {
                case TextDiffKind.Added:
                    added++;
                    break;
                case TextDiffKind.Removed:
                    removed++;
                    break;
                default:
                    unchanged++;
                    break;
            }
        }
        return (added, removed, unchanged);
    }

    private static void AppendLcsDiff(
        List<TextDiffLine> result,
        string[] left,
        string[] right,
        int offset,
        int m,
        int n)
    {
        var lcs = new int[m + 1, n + 1];
        for (var i = m - 1; i >= 0; i--)
        {
            for (var j = n - 1; j >= 0; j--)
            {
                lcs[i, j] = string.Equals(left[offset + i], right[offset + j], StringComparison.Ordinal)
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        var a = 0;
        var b = 0;
        while (a < m && b < n)
        {
            if (string.Equals(left[offset + a], right[offset + b], StringComparison.Ordinal))
            {
                result.Add(new TextDiffLine(offset + a + 1, offset + b + 1, TextDiffKind.Unchanged, " ", left[offset + a]));
                a++;
                b++;
            }
            else if (lcs[a + 1, b] >= lcs[a, b + 1])
            {
                result.Add(new TextDiffLine(offset + a + 1, null, TextDiffKind.Removed, "-", left[offset + a]));
                a++;
            }
            else
            {
                result.Add(new TextDiffLine(null, offset + b + 1, TextDiffKind.Added, "+", right[offset + b]));
                b++;
            }
        }

        while (a < m)
        {
            result.Add(new TextDiffLine(offset + a + 1, null, TextDiffKind.Removed, "-", left[offset + a]));
            a++;
        }

        while (b < n)
        {
            result.Add(new TextDiffLine(null, offset + b + 1, TextDiffKind.Added, "+", right[offset + b]));
            b++;
        }
    }

    private static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return [];
        return text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Split('\n');
    }
}

public sealed record ObjectVersionSnapshot(
    Guid Id,
    DateTimeOffset CapturedAt,
    string DatabaseKey,
    DatabaseObjectType ObjectType,
    string ObjectName,
    string DdlScript)
{
    public string TimestampText => CapturedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    public int LineCount => string.IsNullOrEmpty(DdlScript)
        ? 0
        : DdlScript.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Length;
}

public sealed class ObjectVersionHistoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _filePath;
    private int _maxVersionsPerObject;

    public int MaxVersionsPerObject
    {
        get => _maxVersionsPerObject;
        set => _maxVersionsPerObject = Math.Max(1, value);
    }
    private readonly object _gate = new();
    private List<ObjectVersionSnapshot> _snapshots;

    public ObjectVersionHistoryStore(string? filePath = null, int maxVersionsPerObject = 50)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(AppDataFolder.Path, "object-history.json")
            : filePath;
        _maxVersionsPerObject = Math.Max(1, maxVersionsPerObject);
        _snapshots = Load();
    }

    public static bool IsTrackedObjectType(DatabaseObjectType type) =>
        type is DatabaseObjectType.Procedure
            or DatabaseObjectType.Function
            or DatabaseObjectType.Package
            or DatabaseObjectType.Trigger
            or DatabaseObjectType.View;

    public ObjectVersionSnapshot? Record(
        string databaseKey,
        DatabaseObjectType type,
        string name,
        string ddlScript,
        DateTimeOffset? capturedAt = null)
    {
        if (string.IsNullOrWhiteSpace(databaseKey)
            || string.IsNullOrWhiteSpace(name)
            || string.IsNullOrWhiteSpace(ddlScript)
            || !IsTrackedObjectType(type))
        {
            return null;
        }

        lock (_gate)
        {
            var latest = _snapshots.FirstOrDefault(s => Matches(s, databaseKey, type, name));
            if (latest is not null && string.Equals(latest.DdlScript, ddlScript, StringComparison.Ordinal))
                return null;

            var snapshot = new ObjectVersionSnapshot(
                Guid.NewGuid(),
                capturedAt ?? DateTimeOffset.UtcNow,
                databaseKey,
                type,
                name,
                ddlScript);

            _snapshots.Insert(0, snapshot);

            var count = 0;
            for (var i = 0; i < _snapshots.Count; i++)
            {
                if (!Matches(_snapshots[i], databaseKey, type, name))
                    continue;
                count++;
                if (count > _maxVersionsPerObject)
                {
                    _snapshots.RemoveAt(i);
                    i--;
                }
            }

            Save();
            return snapshot;
        }
    }

    public IReadOnlyList<ObjectVersionSnapshot> List(string databaseKey, DatabaseObjectType type, string name)
    {
        lock (_gate)
        {
            return _snapshots
                .Where(s => Matches(s, databaseKey, type, name))
                .OrderByDescending(s => s.CapturedAt)
                .ToList();
        }
    }

    public void Clear(string databaseKey, DatabaseObjectType type, string name)
    {
        lock (_gate)
        {
            if (_snapshots.RemoveAll(s => Matches(s, databaseKey, type, name)) > 0)
                Save();
        }
    }

    private static bool Matches(ObjectVersionSnapshot s, string databaseKey, DatabaseObjectType type, string name) =>
        s.ObjectType == type
        && string.Equals(s.DatabaseKey, databaseKey, StringComparison.OrdinalIgnoreCase)
        && string.Equals(s.ObjectName, name, StringComparison.OrdinalIgnoreCase);

    private List<ObjectVersionSnapshot> Load()
    {
        if (!File.Exists(_filePath))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<ObjectVersionSnapshot>>(File.ReadAllText(_filePath), JsonOptions) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temporary = _filePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_snapshots, JsonOptions));
            File.Move(temporary, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort local history persistence.
        }
    }
}
