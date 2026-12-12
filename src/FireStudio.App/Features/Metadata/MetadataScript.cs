using System.Globalization;
using System.IO;
using System.Text;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Metadata;

internal static class MetadataScript
{
    internal static string ForObject(string source, DatabaseObjectType type, string name, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var terminators = new List<string>();
        var statements = SqlScript.SplitChunk(source, ";", final: true, terminators, out _, out _);
        var script = new StringBuilder();
        var terminator = ";";
        var tableIndexes = new HashSet<string>(StringComparer.Ordinal);
        var foundDefinition = false;
        var hasChanges = false;

        for (var index = 0; index < statements.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var statement = statements[index];
            var text = statement.Text;
            var tokens = SqlLexer.Tokenize(text);
            tokens.RemoveAll(item => item.Kind == SqlTokenKind.Comment);
            if (tokens.Count == 0)
                continue;

            string Word(int at) => at < tokens.Count ? SqlLexer.Word(text, tokens[at]) : string.Empty;
            string Name(int at) => at < tokens.Count ? Ddl.StoredName(text[tokens[at].Start..tokens[at].End]) : string.Empty;
            int Find(string word) => tokens.FindIndex(item => SqlLexer.Word(text, item) == word);
            bool Matches(string kind, int at) => MatchesKind(type, kind) && Name(at) == name;

            var verb = Word(0);
            if (verb == "SET" && Word(1) == "SQL" && Word(2) == "DIALECT")
            {
                Append(statement, terminators[index]);
                continue;
            }
            if (verb == "COMMIT" && hasChanges)
            {
                Append(statement, terminators[index]);
                hasChanges = false;
                continue;
            }

            bool matches;
            if (verb is "CREATE" or "RECREATE" or "ALTER" or "DECLARE")
            {
                var kindAt = verb == "CREATE" && Word(1) == "OR" && Word(2) == "ALTER" ? 3 : 1;
                while (Word(kindAt) is "GLOBAL" or "TEMPORARY" or "UNIQUE" or "ASCENDING" or "DESCENDING" or "EXTERNAL")
                    kindAt++;
                var kind = Word(kindAt);
                var nameAt = kindAt + 1;
                if (kind == "PACKAGE" && Word(nameAt) == "BODY")
                    nameAt++;
                matches = Matches(kind, nameAt);
                foundDefinition |= matches && verb != "ALTER";

                if (type == DatabaseObjectType.Table && kind == "INDEX")
                {
                    var indexName = Name(nameAt);
                    if (Word(nameAt + 1) == "ON" && Name(nameAt + 2) == name)
                        tableIndexes.Add(indexName);
                    matches = tableIndexes.Contains(indexName);
                }
            }
            else if (verb == "COMMENT" && Word(1) == "ON")
            {
                var kind = Word(2);
                var parameter = Word(3) == "PARAMETER";
                var nameAt = parameter ? 4 : 3;
                var packagedRoutine = kind is "FUNCTION" or "PROCEDURE" && Word(nameAt + (parameter ? 3 : 1)) == ".";
                matches = packagedRoutine
                    ? type == DatabaseObjectType.Package && Name(nameAt) == name
                    : Matches(kind, nameAt)
                        || (kind == "COLUMN" && type is DatabaseObjectType.Table or DatabaseObjectType.View && Name(nameAt) == name)
                        || (kind == "INDEX" && tableIndexes.Contains(Name(nameAt)));
            }
            else if (verb == "GRANT")
            {
                var on = Find("ON");
                var to = Find("TO");
                matches = type == DatabaseObjectType.Role &&
                    ((on < 0 && Name(Word(1) == "DEFAULT" ? 2 : 1) == name)
                        || (to >= 0 && Word(to + 1) == "ROLE" && Name(to + 2) == name));
                if (on >= 0 && on < to)
                {
                    var kind = Word(on + 1);
                    matches |= Matches(kind, on + 2)
                        || (on + 2 == to && type is DatabaseObjectType.Table or DatabaseObjectType.View && Name(on + 1) == name);
                }
            }
            else
            {
                matches = false;
            }

            if (matches)
            {
                Append(statement, terminators[index]);
                hasChanges = true;
            }
        }

        if (!foundDefinition)
            throw new IOException(string.Format(CultureInfo.CurrentCulture, Strings.Metadata_ObjectMissing, name));

        SwitchTerminator(";");
        return script.ToString();

        void Append(SqlStatement statement, string nextTerminator)
        {
            SwitchTerminator(nextTerminator);
            script.Append(source, statement.Start, statement.Stop - statement.Start).AppendLine().AppendLine();
        }

        void SwitchTerminator(string next)
        {
            if (terminator == next)
                return;
            script.Append("SET TERM ").Append(next).Append(' ').AppendLine(terminator).AppendLine();
            terminator = next;
        }
    }

    private static bool MatchesKind(DatabaseObjectType type, string kind) => type switch
    {
        DatabaseObjectType.Generator => kind is "GENERATOR" or "SEQUENCE",
        _ => kind.Equals(type.ToString(), StringComparison.OrdinalIgnoreCase),
    };
}
