using System.Globalization;
using FireStudio.Bridge;

namespace FireStudio.App.Features.TableData;

// The inverse of ValueFormatter: parses what a user typed into a grid cell back into the CLR
// value ExecuteAsync expects for that column's kind. Empty text stays '' for text columns and
// becomes NULL for non-text columns (Ctrl+0 / Set NULL sets any cell to NULL). Throws
// FormatException on anything else that doesn't parse; the grid's binding turns that into its
// normal cell-edit validation error.
public static class ValueParser
{
    public static object? Parse(string text, ResultColumnKind kind)
    {
        if (kind == ResultColumnKind.Text)
            return text;

        if (text.Length == 0)
            return null;

        return kind switch
        {
            ResultColumnKind.Boolean => ParseBoolean(text),
            ResultColumnKind.Integer => long.Parse(text, CultureInfo.InvariantCulture),
            ResultColumnKind.Decimal => ParseDecimal(text),
            ResultColumnKind.Float => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture),
            ResultColumnKind.Date => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            ResultColumnKind.Time => TimeOnly.Parse(text, CultureInfo.InvariantCulture),
            ResultColumnKind.Timestamp => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.None),
            ResultColumnKind.Text => text,
            _ => throw new FormatException("Values of this type can't be edited here."),
        };
    }

    // Like the bridge, keeps numbers with more digits than System.Decimal holds as text
    // (INT128, DECFLOAT), so nothing is rounded; Firebird parses them itself.
    private static object ParseDecimal(string text)
    {
        try
        {
            return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        catch (OverflowException)
        {
            return text.Trim();
        }
    }

    private static bool ParseBoolean(string text) => text.Trim().ToLowerInvariant() switch
    {
        "true" or "1" or "yes" => true,
        "false" or "0" or "no" => false,
        _ => throw new FormatException($"'{text}' is not a valid boolean (try true/false)."),
    };
}
