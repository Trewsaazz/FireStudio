namespace FireStudio.App.Features.SqlEditor;

public enum SqlTokenKind
{
    Identifier,       // Names: tables, columns, aliases, variables
    QuotedIdentifier, // "Mixed Case Name"
    Keyword,          // SELECT, CREATE, BEGIN, ...
    Type,             // INTEGER, VARCHAR, ...
    BuiltIn,          // Built-in functions (COUNT(, SUBSTRING() and context variables (CURRENT_DATE)
    Function,         // Any other name called like a function: my_udf(...)
    String,           // 'text', q'{text}', x'0A'
    Number,           // 12, 1.5, 2e10, 0xFF
    Comment,          // -- line, /* block */
    Parameter,        // :name, ?
    Operator,         // Punctuation and operators, one character each
}

public readonly record struct SqlToken(SqlTokenKind Kind, int Start, int Length)
{
    public int End => Start + Length;
}

// Splits Firebird SQL (and PSQL) into tokens, for highlighting and for finding where statements
// end. It never fails: an unterminated string or comment runs to the end of the text. Whitespace
// is not returned.
public static class SqlLexer
{
    public static List<SqlToken> Tokenize(string text)
    {
        var tokens = new List<SqlToken>();
        var n = text.Length;
        var i = 0;
        while (i < n)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            var start = i;
            var next = i + 1 < n ? text[i + 1] : '\0';
            SqlTokenKind kind;
            if (c == '-' && next == '-')
            {
                var end = text.IndexOf('\n', i);
                i = end < 0 ? n : end;
                kind = SqlTokenKind.Comment;
            }
            else if (c == '/' && next == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 2;
                kind = SqlTokenKind.Comment;
            }
            else if (c == '\'')
            {
                i = SkipQuoted(text, i, '\'');
                kind = SqlTokenKind.String;
            }
            else if (c is 'q' or 'Q' && next == '\'' && i + 2 < n)
            {
                i = SkipAlternativeString(text, i);
                kind = SqlTokenKind.String;
            }
            else if (c is 'x' or 'X' && next == '\'')
            {
                i = SkipQuoted(text, i + 1, '\'');
                kind = SqlTokenKind.String;
            }
            else if (c == '"')
            {
                i = SkipQuoted(text, i, '"');
                kind = SqlTokenKind.QuotedIdentifier;
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(next)))
            {
                i = SkipNumber(text, i);
                kind = SqlTokenKind.Number;
            }
            else if (c == ':' && (IsIdentifierStart(next) || next == '"'))
            {
                i = next == '"' ? SkipQuoted(text, i + 1, '"') : SkipIdentifier(text, i + 1);
                kind = SqlTokenKind.Parameter;
            }
            else if (c == '?')
            {
                i++;
                kind = SqlTokenKind.Parameter;
            }
            else if (IsIdentifierStart(c))
            {
                i = SkipIdentifier(text, i);
                kind = SqlTokenKind.Identifier; // Classified below, once the neighbours are known.
            }
            else
            {
                i++;
                kind = SqlTokenKind.Operator;
            }

            tokens.Add(new SqlToken(kind, start, i - start));
        }

        Classify(text, tokens);
        return tokens;
    }

    // The upper-case text of a word token.
    public static string Word(string text, SqlToken token) => text.Substring(token.Start, token.Length).ToUpperInvariant();

    public static bool IsKeyword(string upperWord) => Keywords.Contains(upperWord);

    // Whether a name reads as a keyword, type or context variable, so it needs quotes to be taken
    // as a name.
    public static bool IsReservedLooking(string upperWord) =>
        Keywords.Contains(upperWord) || Types.Contains(upperWord) || ContextVariables.Contains(upperWord);

    // Keywords, types, built-in functions and context variables, in alphabetical order: what SQL
    // completion offers besides names.
    // (Built on first use: the word sets are initialized further down.)
    public static IReadOnlyList<string> CompletionWords => _completionWords ??=
        [.. Keywords.Concat(Types).Concat(BuiltIns).Concat(ContextVariables).Distinct().Order(StringComparer.Ordinal)];

    private static IReadOnlyList<string>? _completionWords;

    // Words become keywords, types or built-ins; a name followed by "(" is a function call, except
    // where the parenthesis lists columns (INSERT INTO t (...), CREATE TABLE t (...), ON t (...)).
    private static void Classify(string text, List<SqlToken> tokens)
    {
        string? previousWord = null;
        var afterDot = false;
        for (var t = 0; t < tokens.Count; t++)
        {
            var token = tokens[t];
            if (token.Kind == SqlTokenKind.Comment)
                continue;

            if (token.Kind != SqlTokenKind.Identifier)
            {
                afterDot = token.Kind == SqlTokenKind.Operator && text[token.Start] == '.';
                if (token.Kind != SqlTokenKind.Operator)
                    previousWord = null;
                continue;
            }

            var word = Word(text, token);
            var called = NextSignificant(text, tokens, t) == '(';
            SqlTokenKind kind;
            if (afterDot)
                kind = called ? SqlTokenKind.Function : SqlTokenKind.Identifier;
            else if (Types.Contains(word))
                kind = SqlTokenKind.Type;
            else if (BuiltIns.Contains(word) && called || ContextVariables.Contains(word))
                kind = SqlTokenKind.BuiltIn;
            else if (Keywords.Contains(word))
                kind = SqlTokenKind.Keyword;
            else if (called && (previousWord is null || !NamesColumnsNext.Contains(previousWord)))
                kind = SqlTokenKind.Function;
            else
                kind = SqlTokenKind.Identifier;

            tokens[t] = token with { Kind = kind };
            previousWord = kind == SqlTokenKind.Keyword ? word : null;
            afterDot = false;
        }
    }

    private static char NextSignificant(string text, List<SqlToken> tokens, int index)
    {
        for (var t = index + 1; t < tokens.Count; t++)
        {
            if (tokens[t].Kind != SqlTokenKind.Comment)
                return tokens[t].Kind == SqlTokenKind.Operator ? text[tokens[t].Start] : '\0';
        }
        return '\0';
    }

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    private static int SkipIdentifier(string text, int i)
    {
        while (i < text.Length && IsIdentifierPart(text[i]))
            i++;
        return i;
    }

    // From an opening quote to just past its closing one; a doubled quote is part of the text.
    private static int SkipQuoted(string text, int i, char quote)
    {
        i++;
        while (i < text.Length)
        {
            if (text[i] == quote)
            {
                if (i + 1 < text.Length && text[i + 1] == quote)
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        return text.Length;
    }

    // q'{...}': the character after the quote opens the text, its pair (or itself) and a quote close it.
    private static int SkipAlternativeString(string text, int i)
    {
        var open = text[i + 2];
        var close = open switch { '(' => ')', '[' => ']', '{' => '}', '<' => '>', _ => open };
        var end = text.IndexOf($"{close}'", i + 3, StringComparison.Ordinal);
        return end < 0 ? text.Length : end + 2;
    }

    private static int SkipNumber(string text, int i)
    {
        var n = text.Length;
        if (text[i] == '0' && i + 1 < n && text[i + 1] is 'x' or 'X')
        {
            i += 2;
            while (i < n && char.IsAsciiHexDigit(text[i]))
                i++;
            return i;
        }

        while (i < n && char.IsAsciiDigit(text[i]))
            i++;
        if (i < n && text[i] == '.')
        {
            i++;
            while (i < n && char.IsAsciiDigit(text[i]))
                i++;
        }
        if (i < n && text[i] is 'e' or 'E')
        {
            var j = i + 1;
            if (j < n && text[j] is '+' or '-')
                j++;
            if (j < n && char.IsAsciiDigit(text[j]))
            {
                i = j;
                while (i < n && char.IsAsciiDigit(text[i]))
                    i++;
            }
        }
        return i;
    }

    private static HashSet<string> Set(string words) =>
        new(words.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    // Keywords that name a table whose column list follows in parentheses.
    private static readonly HashSet<string> NamesColumnsNext = Set("INTO TABLE VIEW ON REFERENCES WITH RECURSIVE");

    private static readonly HashSet<string> Types = Set("""
        BIGINT BINARY BLOB BOOLEAN CHAR CHARACTER DATE DEC DECFLOAT DECIMAL DOUBLE FLOAT INT INT128 INTEGER
        NCHAR NUMERIC PRECISION REAL SMALLINT TIME TIMESTAMP VARBINARY VARCHAR VARYING
        """);

    // Built-in functions: shown as built-ins when called, as keywords (LEFT JOIN) or names otherwise.
    private static readonly HashSet<string> BuiltIns = Set("""
        ABS ACOS ACOSH ASCII_CHAR ASCII_VAL ASIN ASINH ATAN ATAN2 ATANH AVG BASE64_DECODE BASE64_ENCODE
        BIN_AND BIN_NOT BIN_OR BIN_SHL BIN_SHR BIN_XOR BIT_LENGTH BLOB_APPEND CAST CEIL CEILING CHAR_LENGTH
        CHAR_TO_UUID CHARACTER_LENGTH COALESCE COMPARE_DECFLOAT CORR COS COSH COT COUNT COVAR_POP COVAR_SAMP
        CRYPT_HASH CUME_DIST DATEADD DATEDIFF DECODE DECRYPT DENSE_RANK ENCRYPT EXP EXTRACT FIRST_DAY
        FIRST_VALUE FLOOR GEN_ID GEN_UUID HASH HEX_DECODE HEX_ENCODE IIF LAG LAST_DAY LAST_VALUE LEAD LEFT
        LIST LN LOG LOG10 LOWER LPAD MAKE_DBKEY MAX MAXVALUE MIN MINVALUE MOD NORMALIZE_DECFLOAT NTH_VALUE
        NTILE NULLIF OCTET_LENGTH OVERLAY PERCENT_RANK PI POSITION POWER QUANTIZE RAND RANK RDB$ERROR
        RDB$GET_CONTEXT RDB$GET_TRANSACTION_CN RDB$ROLE_IN_USE RDB$SET_CONTEXT RDB$SYSTEM_PRIVILEGE REPLACE
        REVERSE RIGHT ROUND ROW_NUMBER RPAD RSA_DECRYPT RSA_ENCRYPT RSA_PRIVATE RSA_PUBLIC RSA_SIGN_HASH
        RSA_VERIFY_HASH SIGN SIN SINH SQRT STDDEV_POP STDDEV_SAMP SUBSTRING SUM TAN TANH TOTALORDER TRIM TRUNC
        UNICODE_CHAR UNICODE_VAL UPPER UUID_TO_CHAR VAR_POP VAR_SAMP
        """);

    // Context variables: built-ins without parentheses.
    private static readonly HashSet<string> ContextVariables = Set("""
        CURRENT_CONNECTION CURRENT_DATE CURRENT_ROLE CURRENT_TIME CURRENT_TIMESTAMP CURRENT_TRANSACTION
        CURRENT_USER DELETING GDSCODE INSERTING LOCALTIME LOCALTIMESTAMP RESETTING ROW_COUNT SQLCODE SQLSTATE
        UPDATING
        """);

    // Firebird 5's reserved words and the non-reserved ones that read as keywords. Non-reserved
    // words that are common column names (NAME, TYPE, DATA, SOURCE, LENGTH, ...) are left out, so
    // a column called "name" does not look like a keyword.
    private static readonly HashSet<string> Keywords = Set("""
        ABSOLUTE ACTION ACTIVE ADD ADMIN AFTER ALL ALTER ALWAYS AND ANY AS ASC ASCENDING AT AUTO AUTONOMOUS
        AVG BEFORE BEGIN BETWEEN BLOCK BODY BOTH BREAK BY CALLER CASCADE CASE CHARACTER CHECK CLOSE COLLATE
        COLLATION COLUMN COMMENT COMMIT COMMITTED COMPUTED CONDITIONAL CONNECT CONSISTENCY CONSTRAINT
        CONTAINING CONTINUE COUNT CREATE CROSS CURRENT CURSOR DATABASE DAY DECLARE DEFAULT DEFINER
        DELETE DESC DESCENDING DETERMINISTIC DISCONNECT DISTINCT DO DOMAIN DROP ELSE END ENGINE
        ENTRY_POINT ESCAPE EXCEPTION EXECUTE EXISTS EXIT EXTERNAL EXTRACT FALSE FETCH FILTER FIRST
        FOLLOWING FOR FOREIGN FROM FULL FUNCTION GENERATED GENERATOR GLOBAL GRANT GRANTED GROUP HAVING HOUR
        IDENTITY IF IGNORE IN INACTIVE INCREMENT INDEX INNER INSENSITIVE INSERT INTO INVOKER IS ISOLATION JOIN KEY
        LAST LATERAL LEADING LEAVE LEFT LIKE LIMBO LOCAL LOCK LONG MATCHED MATCHING MAX
        MERGE MIN MINUTE MONTH NATIONAL NATURAL NEXT NO NOT NULL NULLS OF OFFSET ON ONLY OPEN OPTION OR
        ORDER OUTER OVER OVERRIDING PACKAGE PARAMETER PARTITION PLAN POSITION
        POST_EVENT PRECEDING PRESERVE PRIMARY PRIVILEGES PROCEDURE PUBLICATION RANGE RDB$DB_KEY
        RDB$RECORD_VERSION READ RECORD_VERSION RECREATE RECURSIVE REFERENCES RELEASE RESTART RESTRICT RETAIN
        RETURN RETURNING RETURNING_VALUES RETURNS REVOKE RIGHT ROLE ROLLBACK ROW ROWS SAVEPOINT SCROLL SECOND
        SECURITY SELECT SENSITIVE SEQUENCE SET SHADOW SIMILAR SKIP SNAPSHOT SOME SQL
        START STATEMENT SUB_TYPE SUM SUSPEND TABLE TEMPORARY TERM THEN TIES TO TRAILING TRANSACTION
        TRIGGER TRUE UNBOUNDED UNCOMMITTED UNION UNIQUE UNKNOWN UPDATE USER USING VALUE VALUES
        VARIABLE VIEW WAIT WHEN WHERE WHILE WINDOW WITH WITHOUT WORK WRITE YEAR ZONE
        """);
}
