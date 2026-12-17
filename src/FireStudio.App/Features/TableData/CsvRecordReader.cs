using System.IO;
using System.Text;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.TableData;

internal static class CsvRecordReader
{
    internal static string?[]? Read(TextReader input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (input.Peek() == -1)
            return null;

        var fields = new List<string?>();
        while (true)
        {
            var quoted = input.Peek() == '"';
            var field = quoted ? ReadQuoted(input, token) : ReadUnquoted(input, token);
            fields.Add(!quoted && field == "NULL" ? null : field);

            switch (input.Read())
            {
                case ',':
                    continue;
                case '\r':
                    if (input.Peek() == '\n')
                        input.Read();
                    return fields.ToArray();
                case '\n':
                case -1:
                    return fields.ToArray();
                default:
                    throw new FormatException(Strings.CsvImport_MalformedRecord);
            }
        }
    }

    private static string ReadQuoted(TextReader input, CancellationToken token)
    {
        input.Read();
        var field = new StringBuilder();
        int character;
        while ((character = input.Read()) != -1)
        {
            token.ThrowIfCancellationRequested();
            if (character == '"')
            {
                if (input.Peek() != '"')
                    return field.ToString();
                input.Read();
            }
            field.Append((char)character);
        }
        throw new FormatException(Strings.CsvImport_MalformedRecord);
    }

    private static string ReadUnquoted(TextReader input, CancellationToken token)
    {
        var field = new StringBuilder();
        int character;
        while ((character = input.Peek()) is not (-1 or ',' or '\r' or '\n'))
        {
            token.ThrowIfCancellationRequested();
            if (character == '"')
                throw new FormatException(Strings.CsvImport_MalformedRecord);
            field.Append((char)input.Read());
        }
        return field.ToString();
    }
}
