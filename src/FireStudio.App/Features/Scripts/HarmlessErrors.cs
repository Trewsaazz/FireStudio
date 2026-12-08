using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Scripts;

// Errors a script can shrug off: DROP of something that is not there. A script that starts with a
// row of DROPs, to run again over an old database, would otherwise fail on a new one.
public static class HarmlessErrors
{
    // isc_no_meta_update: the status of a failed DDL statement starts with it.
    private const long NoMetaUpdate = 335544351;

    // The code a DROP of a missing object ends its status with, measured on both engines (Firebird 5
    // Engine13 and 3.0 Engine12, identical): table, view, procedure, function, trigger, index,
    // sequence, exception, domain, package, role, and ALTER TABLE ... DROP of a column or constraint
    // that is not there.
    public static IReadOnlySet<long> NotFoundCodes { get; } = new HashSet<long>
    {
        336397206, // table
        336397207, // view
        336068748, // procedure
        336068649, // function
        336068755, // trigger
        336068656, // index
        335544463, // generator / sequence
        336068752, // exception
        336068697, // domain
        336068864, // package
        336068763, // role
        336068784, // ALTER TABLE ... DROP column
        336068738, // ALTER TABLE ... DROP CONSTRAINT
    }.AsReadOnly();

    // Whether the statement is a DROP (or ALTER TABLE ... DROP ...) that failed because its object
    // is not there. 336397206 also ends "ALTER TABLE no_such ADD ...", so the statement has to be a
    // drop as well as the code a not-found one.
    public static bool IsHarmless(string statement, CoreException error)
    {
        var codes = error.GdsCodes;
        if (codes.Count == 0 || codes[0] != NoMetaUpdate || !NotFoundCodes.Contains(codes[^1]))
            return false;
        return IsDrop(statement);
    }

    private static bool IsDrop(string statement)
    {
        List<string> words = [];
        foreach (var token in SqlLexer.Tokenize(statement))
        {
            if (token.Kind == SqlTokenKind.Comment)
                continue;
            words.Add(SqlLexer.Word(statement, token));
        }

        if (words is ["DROP", ..])
            return true;
        // ALTER TABLE name DROP ...: the table's name is word 2.
        return words is ["ALTER", "TABLE", _, "DROP", ..];
    }
}
