using System.Text;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.History;

// Hides the passwords in SQL before it is kept anywhere: the string after PASSWORD (CREATE / ALTER
// USER, and the like) becomes '***'. Found with the lexer, so a 'password' inside a string or a
// comment, or a column called PASSWORD, is left alone.
public static class SqlRedaction
{
    private const string Hidden = "'***'";

    public static string Redact(string sql)
    {
        var tokens = SqlLexer.Tokenize(sql);
        List<SqlToken> secrets = [];
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind is not (SqlTokenKind.Keyword or SqlTokenKind.Identifier) || SqlLexer.Word(sql, tokens[i]) != "PASSWORD")
                continue;
            var next = i + 1;
            while (next < tokens.Count && tokens[next].Kind == SqlTokenKind.Comment)
                next++;
            if (next < tokens.Count && tokens[next].Kind == SqlTokenKind.String)
                secrets.Add(tokens[next]);
        }
        if (secrets.Count == 0)
            return sql;

        var redacted = new StringBuilder(sql);
        for (var i = secrets.Count - 1; i >= 0; i--)
            redacted.Remove(secrets[i].Start, secrets[i].Length).Insert(secrets[i].Start, Hidden);
        return redacted.ToString();
    }
}
