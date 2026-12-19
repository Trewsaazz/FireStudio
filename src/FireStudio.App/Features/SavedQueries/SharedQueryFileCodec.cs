using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FireStudio.App.Features.SavedQueries;

public sealed record ParsedSharedQueryFile(
    SavedQuery Query,
    IReadOnlyList<string> UnknownDirectives);

public static class SharedQueryFileCodec
{
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static ParsedSharedQueryFile Parse(string content, string fileName, string folder, DateTimeOffset fileModifiedUtc)
    {
        var normalized = (content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var title = string.Empty;
        var descriptionLines = new List<string>();
        var tags = new List<string>();
        var parameters = new List<SavedQueryParameter>();
        var unknownDirectives = new List<string>();

        var bodyStart = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("-- @", StringComparison.Ordinal))
            {
                bodyStart = i + 1;
                var directive = trimmed[4..];
                var colon = directive.IndexOf(':');
                if (colon <= 0)
                {
                    unknownDirectives.Add(trimmed);
                    continue;
                }

                var key = directive[..colon].Trim();
                var value = directive[(colon + 1)..].Trim();
                if (key.Equals("title", StringComparison.OrdinalIgnoreCase))
                {
                    title = value;
                }
                else if (key.Equals("description", StringComparison.OrdinalIgnoreCase))
                {
                    descriptionLines.Add(value);
                }
                else if (key.Equals("tags", StringComparison.OrdinalIgnoreCase))
                {
                    tags.AddRange(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                }
                else if (key.Equals("param", StringComparison.OrdinalIgnoreCase))
                {
                    if (ParseParamDirective(value) is { } param)
                        parameters.Add(param);
                }
                else
                {
                    unknownDirectives.Add(trimmed);
                }
                continue;
            }

            if (i == bodyStart && string.IsNullOrWhiteSpace(line))
            {
                bodyStart = i + 1;
                continue;
            }

            break;
        }

        var sql = string.Join(Environment.NewLine, lines.Skip(bodyStart)).TrimEnd();
        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileNameWithoutExtension(fileName);

        var query = new SavedQuery
        {
            Id = DeterministicGuid($"{folder}/{fileName}"),
            Title = title.Trim(),
            Description = string.Join(Environment.NewLine, descriptionLines).Trim(),
            Sql = sql,
            Folder = SavedQueryClassifier.NormalizeFolder(folder),
            Tags = SavedQueryClassifier.NormalizeTags(tags),
            Parameters = SavedQueryClassifier.ReconcileParameters(sql, parameters),
            CreatedUtc = fileModifiedUtc,
            UpdatedUtc = fileModifiedUtc,
        };

        return new ParsedSharedQueryFile(query, unknownDirectives);
    }

    public static string Serialize(SavedQuery query, IReadOnlyList<string>? unknownDirectives = null)
    {
        var sb = new StringBuilder();
        sb.Append("-- @title: ").AppendLine(SingleLine(query.Title));

        if (!string.IsNullOrWhiteSpace(query.Description))
        {
            var descLines = query.Description
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n');
            foreach (var descLine in descLines)
                sb.Append("-- @description: ").AppendLine(descLine.TrimEnd());
        }

        if (query.Tags.Count > 0)
            sb.Append("-- @tags: ").AppendLine(string.Join(", ", SavedQueryClassifier.NormalizeTags(query.Tags)));

        foreach (var param in query.Parameters)
        {
            sb.Append("-- @param: ")
                .Append(SingleLine(param.Name))
                .Append(" | ").Append(SingleLine(param.TypeHint))
                .Append(" | ").Append(SingleLine(param.DefaultValue))
                .Append(" | ").AppendLine(SingleLine(param.Description));
        }

        if (unknownDirectives is not null)
        {
            foreach (var unknown in unknownDirectives)
                sb.AppendLine(unknown);
        }

        if (!string.IsNullOrWhiteSpace(query.Sql))
        {
            sb.AppendLine();
            sb.AppendLine(query.Sql.TrimEnd());
        }

        return sb.ToString();
    }

    public static string ComputeHash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static string ComputeHash(string content) => ComputeHash(Encoding.UTF8.GetBytes(content ?? string.Empty));

    public static string SanitizeFileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var sb = new StringBuilder();
        foreach (var ch in (title ?? string.Empty).Trim())
        {
            if (invalid.Contains(ch) || ch is '/' or '\\')
                sb.Append('_');
            else
                sb.Append(ch);
        }

        var cleaned = sb.ToString().Trim(' ', '.');
        while (cleaned.Contains("..", StringComparison.Ordinal))
            cleaned = cleaned.Replace("..", "_", StringComparison.Ordinal);

        if (string.IsNullOrWhiteSpace(cleaned) || ReservedDeviceNames.Contains(cleaned))
            cleaned = string.IsNullOrWhiteSpace(cleaned) ? "query" : $"query_{cleaned}";

        return cleaned + ".sql";
    }

    public static string ResolveSafePath(string rootDirectory, string relativeFolder, string fileName)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            throw new ArgumentException("Root directory is required.", nameof(rootDirectory));

        var rootFull = Path.GetFullPath(rootDirectory);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
            rootFull += Path.DirectorySeparatorChar;

        var safeFolder = SavedQueryClassifier.NormalizeFolder(relativeFolder);
        var parts = string.IsNullOrEmpty(safeFolder)
            ? Array.Empty<string>()
            : safeFolder.Split('/');
        foreach (var part in parts)
        {
            if (part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || ReservedDeviceNames.Contains(part))
                throw new InvalidOperationException($"Unsafe folder segment: '{part}'.");
        }

        var safeFile = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeFile)
            || !string.Equals(safeFile, fileName, StringComparison.Ordinal)
            || safeFile.Contains("..", StringComparison.Ordinal)
            || ReservedDeviceNames.Contains(Path.GetFileNameWithoutExtension(safeFile)))
        {
            throw new InvalidOperationException($"Unsafe file name: '{fileName}'.");
        }

        var combined = parts.Length == 0
            ? Path.Combine(rootFull, safeFile)
            : Path.Combine(new[] { rootFull }.Concat(parts).Append(safeFile).ToArray());

        var full = Path.GetFullPath(combined);
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Resolved path escapes the shared library root.");

        return full;
    }

    private static SavedQueryParameter? ParseParamDirective(string value)
    {
        var parts = value.Split('|');
        var name = parts.Length > 0 ? parts[0].Trim() : string.Empty;
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var type = parts.Length > 1 ? parts[1].Trim() : string.Empty;
        var def = parts.Length > 2 ? parts[2].Trim() : string.Empty;
        var desc = parts.Length > 3 ? string.Join("|", parts.Skip(3)).Trim() : string.Empty;
        return new SavedQueryParameter(name, desc, type, def);
    }

    private static string SingleLine(string text) =>
        (text ?? string.Empty).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();

    private static Guid DeterministicGuid(string seed)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return new Guid(hash.AsSpan(0, 16));
    }
}
