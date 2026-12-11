using System.Text.RegularExpressions;
using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Debugger.Instrumentation;

// How the instrumented block records a variable (plan section 7.2): which trace column carries its value.
public enum CaptureKind
{
    // Numbers, dates, booleans, time zone types: CAST(x AS VARCHAR(64)) in FS$T.
    Scalar,

    // FLOAT and DOUBLE PRECISION: exactly, in FS$N.
    Double,

    // CHAR, VARCHAR of a real character set: the first characters in FS$T and the length in FS$L.
    String,

    // OCTETS and NONE strings (whose bytes need not be valid text): the first bytes in FS$B, the length in FS$L.
    Bytes,

    // BLOB SUB_TYPE TEXT: like String.
    BlobText,

    // Binary BLOBs: like Bytes.
    BlobBytes,

    // Arrays: not recorded.
    Unsupported,
}

// A declared type as Firebird sees it: how to capture it, and its name as Firebird shows it (a domain or TYPE OF
// resolves to its base type, "NUMERIC(18,2)").
public sealed record ResolvedType(CaptureKind Kind, string Display);

// Resolves the type text of a parameter or declaration, domains and TYPE OF included, by asking Firebird for the
// column that `select cast(null as <type>) from rdb$database` has. Answers are kept for the life of the resolver.
public sealed partial class TypeResolver(IDatabaseSession session)
{
    private readonly Dictionary<string, ResolvedType> _cache = new(StringComparer.OrdinalIgnoreCase);

    // The type text as Firebird should read it in a CAST: NOT NULL, COLLATE and a default are not part of a type there.
    public static string Clean(string typeText) => Spaces().Replace(Collate().Replace(NotNull().Replace(typeText, " "), " "), " ").Trim();

    public async Task<ResolvedType> ResolveAsync(string typeText, CancellationToken cancellationToken = default)
    {
        var key = Clean(typeText);
        if (_cache.TryGetValue(key, out var known))
            return known;

        var result = await session.ExecuteAsync($"select cast(null as {key}) from rdb$database", maxRows: 1, cancellationToken: cancellationToken);
        var resolved = Classify(result.Columns[0]);
        _cache[key] = resolved;
        return resolved;
    }

    public static ResolvedType Classify(ResultColumn column)
    {
        var name = column.TypeName.ToUpperInvariant();
        if (name.StartsWith("BLOB", StringComparison.Ordinal))
            return new ResolvedType(column.Kind == ResultColumnKind.Text && column.CharacterSetId != 0 ? CaptureKind.BlobText : CaptureKind.BlobBytes, column.TypeName);

        var kind = column.Kind switch
        {
            ResultColumnKind.Float => CaptureKind.Double,
            ResultColumnKind.Binary => CaptureKind.Bytes,
            ResultColumnKind.Unknown => CaptureKind.Unsupported,
            ResultColumnKind.Text when name.StartsWith("CHAR", StringComparison.Ordinal) || name.StartsWith("VARCHAR", StringComparison.Ordinal) =>
                column.CharacterSetId == 0 ? CaptureKind.Bytes : CaptureKind.String,
            _ => CaptureKind.Scalar,
        };
        return new ResolvedType(kind, column.TypeName);
    }

    [GeneratedRegex(@"\bnot\s+null\b", RegexOptions.IgnoreCase)]
    private static partial Regex NotNull();

    [GeneratedRegex("""\bcollate\s+("[^"]+"|\w+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Collate();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
