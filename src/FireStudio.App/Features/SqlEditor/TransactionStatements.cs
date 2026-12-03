using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

// What a statement means for the tab's transaction. COMMIT, ROLLBACK and SET TRANSACTION are carried
// out by the editor itself (sent raw, they would end or start Firebird's transaction behind its back);
// everything else goes to Firebird.
public abstract record TransactionStatement
{
    private TransactionStatement() { }

    // COMMIT [WORK] [RETAIN]: RETAIN keeps a transaction open afterwards.
    public sealed record Commit(bool Retain) : TransactionStatement;

    // ROLLBACK [WORK] [RETAIN] (not ROLLBACK TO SAVEPOINT, which is Other).
    public sealed record Rollback(bool Retain) : TransactionStatement;

    // SET TRANSACTION with its isolation, and the options FireStudio cannot honour (as written,
    // upper case); empty when every option is honoured.
    public sealed record SetTransaction(TransactionIsolation Isolation, IReadOnlyList<string> Unsupported) : TransactionStatement;

    // Anything else. ChangesData is false for queries (SELECT, WITH) and savepoints.
    public sealed record Other(bool ChangesData) : TransactionStatement;

    public static TransactionStatement Classify(string sql)
    {
        var words = SqlLexer.Tokenize(sql)
            .Where(token => token.Kind != SqlTokenKind.Comment)
            .Select(token => SqlLexer.Word(sql, token))
            .ToList();
        if (words.Count == 0)
            return new Other(ChangesData: false);

        switch (words[0])
        {
            case "COMMIT" when words.Skip(1).All(word => word is "WORK" or "RETAIN" or "SNAPSHOT"):
                return new Commit(words.Contains("RETAIN"));
            case "ROLLBACK" when words.Skip(1).All(word => word is "WORK" or "RETAIN"):
                return new Rollback(words.Contains("RETAIN"));
            case "SET" when words.Count > 1 && words[1] == "TRANSACTION":
                return ReadSetTransaction(words.Skip(2).ToList());
            case "SELECT" or "WITH" or "SAVEPOINT" or "RELEASE" or "ROLLBACK":
                return new Other(ChangesData: false);
            default:
                return new Other(ChangesData: true);
        }
    }

    // Firebird's SET TRANSACTION defaults to SNAPSHOT. FireStudio's transactions are read-write and
    // never wait for locks, so READ WRITE and NO WAIT are honoured; other options are reported.
    private static SetTransaction ReadSetTransaction(List<string> words)
    {
        var isolation = TransactionIsolation.Snapshot;
        var unsupported = new List<string>();
        var i = 0;

        bool At(params string[] phrase)
        {
            if (i + phrase.Length > words.Count)
                return false;
            for (var k = 0; k < phrase.Length; k++)
            {
                if (words[i + k] != phrase[k])
                    return false;
            }
            i += phrase.Length;
            return true;
        }

        while (i < words.Count)
        {
            if (At("READ", "WRITE") || At("NO", "WAIT") || At("ISOLATION", "LEVEL"))
                continue;
            if (At("SNAPSHOT", "TABLE", "STABILITY"))
                isolation = TransactionIsolation.SnapshotTableStability;
            else if (At("SNAPSHOT"))
                isolation = TransactionIsolation.Snapshot;
            else if (At("READ", "COMMITTED"))
            {
                isolation = TransactionIsolation.ReadCommitted;
                _ = At("RECORD_VERSION") || At("READ", "CONSISTENCY");
            }
            else
            {
                // An option this editor cannot honour, with its argument when it takes one.
                var start = i;
                if (At("READ", "ONLY") || At("NO", "RECORD_VERSION") || At("NO", "AUTO", "UNDO") || At("IGNORE", "LIMBO")
                    || At("AUTO", "COMMIT") || At("RESTART", "REQUESTS"))
                {
                }
                else if (At("LOCK", "TIMEOUT") || At("AT", "NUMBER"))
                {
                    if (i < words.Count)
                        i++;
                }
                else if (At("RESERVING"))
                {
                    i = words.Count;
                }
                else
                {
                    i++;
                }
                unsupported.Add(string.Join(' ', words.Skip(start).Take(i - start)));
            }
        }

        return new SetTransaction(isolation, unsupported);
    }
}
