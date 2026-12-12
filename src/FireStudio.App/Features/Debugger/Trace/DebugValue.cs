using System.Text;

namespace FireStudio.App.Features.Debugger.Trace;

// A variable's value as the trace recorded it. Text covers numbers, dates, booleans and strings (a string cut at the
// recorded length has Length greater than the text); Number is a FLOAT or DOUBLE exactly; Bytes is an OCTETS or
// NONE string, or the start of a binary BLOB. A null IsNull value has none of them. NotAssigned is a variable
// the routine has not given a value yet, which is NULL for SQL too.
public readonly record struct DebugValue(bool IsNull, string? Text, double? Number, byte[]? Bytes, long? Length)
{
    public static readonly DebugValue Null = new(true, null, null, null, null);

    public bool Truncated => Length is { } length && (Text is not null ? length > Text.Length : Bytes is not null && length > Bytes.Length);

    // For a value list or a tooltip: NULL, the text, the number with all its digits, or the bytes as text when they
    // are valid UTF-8 and as 0x... hex when not.
    public string Display()
    {
        if (IsNull)
            return "NULL";
        if (Text is not null)
            return Truncated ? $"{Text}... ({Length} chars)" : Text;
        if (Number is { } number)
            return number.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        if (Bytes is not null)
        {
            string shown;
            try
            {
                shown = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Bytes);
            }
            catch (ArgumentException)
            {
                shown = "0x" + Convert.ToHexString(Bytes);
            }
            return Truncated ? $"{shown}... ({Length} bytes)" : shown;
        }
        return "NULL";
    }
}
