using System.Globalization;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Debugger.Triggers;

public enum DmlKind
{
    Insert,
    Update,
    Delete,
}

public sealed record ParsedDml(
    DmlKind Kind,
    string Table,
    string? Alias,
    IReadOnlyList<string> Columns,
    IReadOnlyList<string> Expressions,
    string? SelectSql,
    string? WhereClause);

public sealed record PlannedTriggerRow(string Label, IReadOnlyDictionary<string, string?> OldValues, IReadOnlyDictionary<string, string?> NewValues);

public sealed record DmlPlanResult(IReadOnlyList<PlannedTriggerRow> Rows, IReadOnlyList<string> Notes);

// Plans emulated trigger execution (plan section 7.7): orders active DML triggers on a table for "Fire all triggers",
// and parses INSERT / UPDATE / DELETE statements into OLD/NEW row values without modifying the database.
public static class TriggerFiringPlanner
{
    public const int MaxRows = 100;

    public static async Task<IReadOnlyList<TriggerChainStep>> LoadChainAsync(
        IDatabaseSession session, DebugTarget editedTrigger, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(editedTrigger.Table) || string.IsNullOrEmpty(editedTrigger.TriggerEvent))
            return [];

        var columns = editedTrigger.Inputs
            .Where(i => i.Name.StartsWith("NEW.", StringComparison.Ordinal))
            .Select(i => i.Name[4..])
            .ToList();

        var objects = await session.ListObjectsAsync(DatabaseObjectType.Trigger, cancellationToken: cancellationToken);
        var steps = new List<TriggerChainStep>();
        var seenEdited = false;

        foreach (var obj in objects)
        {
            if (!string.Equals(obj.Parent, editedTrigger.Table, StringComparison.Ordinal))
                continue;

            var isEdited = string.Equals(obj.Name, editedTrigger.Name, StringComparison.Ordinal);
            var def = await session.DescribeTriggerAsync(obj.Name, cancellationToken);
            if (def.Kind != TriggerKind.Dml)
                continue;

            if (isEdited)
            {
                seenEdited = true;
                PsqlRoutine? parsed = null;
                string? notInstr = null;
                try
                {
                    parsed = PsqlParser.ParseBody(editedTrigger.Body, PsqlRoutineKind.Trigger);
                }
                catch (PsqlSyntaxException ex)
                {
                    notInstr = ex.Message;
                }
                steps.Add(new TriggerChainStep(editedTrigger.Name, editedTrigger.TriggerIsBefore, editedTrigger.TriggerPosition, editedTrigger, parsed, notInstr));
                continue;
            }

            if (!def.Active || !MatchesEvent(def, editedTrigger.TriggerEvent))
                continue;

            var target = DebugTarget.FromTrigger(def, columns, triggerEvent: editedTrigger.TriggerEvent);
            if (!string.IsNullOrEmpty(def.EngineName))
            {
                steps.Add(new TriggerChainStep(def.Name, def.Timing == TriggerTiming.Before, def.Position, target, null, "an external trigger has no PSQL body"));
                continue;
            }

            try
            {
                var parsed = PsqlParser.ParseBody(target.Body, PsqlRoutineKind.Trigger);
                steps.Add(new TriggerChainStep(def.Name, def.Timing == TriggerTiming.Before, def.Position, target, parsed, null));
            }
            catch (PsqlSyntaxException ex)
            {
                steps.Add(new TriggerChainStep(def.Name, def.Timing == TriggerTiming.Before, def.Position, target, null, ex.Message));
            }
        }

        if (!seenEdited)
        {
            var parsed = PsqlParser.ParseBody(editedTrigger.Body, PsqlRoutineKind.Trigger);
            steps.Add(new TriggerChainStep(editedTrigger.Name, editedTrigger.TriggerIsBefore, editedTrigger.TriggerPosition, editedTrigger, parsed, null));
        }

        return [.. steps
            .OrderByDescending(s => s.IsBefore)
            .ThenBy(s => s.Position)
            .ThenBy(s => s.Name, StringComparer.Ordinal)];
    }

    private static bool MatchesEvent(TriggerDefinition def, string triggerEvent) => triggerEvent switch
    {
        "INSERT" => def.OnInsert,
        "UPDATE" => def.OnUpdate,
        "DELETE" => def.OnDelete,
        _ => false,
    };

    public static ParsedDml ParseDml(string sql)
    {
        var tokens = SqlLexer.Tokenize(sql).Where(t => t.Kind != SqlTokenKind.Comment).ToList();
        if (tokens.Count == 0)
            throw new FormatException("Enter an INSERT, UPDATE or DELETE statement.");

        // Trim trailing semicolon if present.
        if (IsOp(sql, tokens, tokens.Count - 1, ';'))
            tokens.RemoveAt(tokens.Count - 1);

        var first = Word(sql, tokens, 0);
        return first switch
        {
            "UPDATE" => ParseUpdate(sql, tokens),
            "DELETE" => ParseDelete(sql, tokens),
            "INSERT" => ParseInsert(sql, tokens),
            _ => throw new FormatException("Only INSERT, UPDATE and DELETE statements are supported."),
        };
    }

    public static async Task<DmlPlanResult> PlanDmlAsync(IDatabaseSession session, string sql, CancellationToken cancellationToken = default)
    {
        var dml = ParseDml(sql);
        var notes = new List<string>();
        var rows = new List<PlannedTriggerRow>();
        var qTable = PsqlInstrumenter.Quote(dml.Table);

        switch (dml.Kind)
        {
            case DmlKind.Delete:
            {
                var alias = dml.Alias is not null ? $" {PsqlInstrumenter.Quote(dml.Alias)}" : string.Empty;
                var where = dml.WhereClause is not null ? $" where {dml.WhereClause}" : string.Empty;
                var res = await session.ExecuteAsync($"select first {MaxRows} * from {qTable}{alias}{where}", maxRows: MaxRows, cancellationToken: cancellationToken);
                for (var r = 0; r < res.Rows.Count; r++)
                {
                    var oldRow = ToDict(res.Columns, res.Rows[r]);
                    rows.Add(new PlannedTriggerRow($"Row {r + 1}: {Summarize(oldRow)}", oldRow, new Dictionary<string, string?>(StringComparer.Ordinal)));
                }
                break;
            }
            case DmlKind.Update:
            {
                var alias = dml.Alias is not null ? $" {PsqlInstrumenter.Quote(dml.Alias)}" : string.Empty;
                var refPrefix = dml.Alias is not null ? PsqlInstrumenter.Quote(dml.Alias) : qTable;
                var where = dml.WhereClause is not null ? $" where {dml.WhereClause}" : string.Empty;
                var res = await session.ExecuteAsync(
                    $"select first {MaxRows} {refPrefix}.rdb$db_key as \"__FS_DB_KEY\", {refPrefix}.* from {qTable}{alias}{where}",
                    maxRows: MaxRows,
                    cancellationToken: cancellationToken);
                var setSelect = string.Join(", ", dml.Expressions);
                for (var r = 0; r < res.Rows.Count; r++)
                {
                    var dbKey = res.Rows[r][0] as byte[];
                    var oldRow = new Dictionary<string, string?>(StringComparer.Ordinal);
                    for (var c = 1; c < res.Columns.Count; c++)
                        oldRow[res.Columns[c].Name] = RowText(res.Rows[r][c]);

                    var newRow = new Dictionary<string, string?>(oldRow, StringComparer.Ordinal);
                    if (dml.Columns.Count > 0 && dbKey is not null)
                    {
                        var eval = await session.ExecuteAsync(
                            $"select {setSelect} from {qTable}{alias} where {refPrefix}.rdb$db_key = ?",
                            [dbKey],
                            cancellationToken: cancellationToken);
                        if (eval.Rows.Count > 0)
                        {
                            for (var c = 0; c < dml.Columns.Count && c < eval.Rows[0].Length; c++)
                                newRow[dml.Columns[c]] = RowText(eval.Rows[0][c]);
                        }
                    }
                    rows.Add(new PlannedTriggerRow($"Row {r + 1}: {Summarize(oldRow)}", oldRow, newRow));
                }
                break;
            }
            case DmlKind.Insert:
            {
                var tableDef = await session.DescribeTableAsync(dml.Table, cancellationToken);
                var targetCols = dml.Columns.Count > 0
                    ? dml.Columns
                    : tableDef.Columns.Where(c => string.IsNullOrEmpty(c.ComputedBy)).Select(c => c.Name).ToList();

                var defaults = new Dictionary<string, string?>(StringComparer.Ordinal);
                foreach (var col in tableDef.Columns)
                {
                    if (targetCols.Contains(col.Name, StringComparer.Ordinal) || !string.IsNullOrEmpty(col.ComputedBy))
                        continue;
                    if (col.Identity)
                    {
                        defaults[col.Name] = null;
                        notes.Add($"{col.Name}: identity column left NULL so no sequence value is consumed.");
                    }
                    else if (!string.IsNullOrWhiteSpace(col.DefaultValue))
                    {
                        if (ContainsSequenceCall(col.DefaultValue))
                        {
                            defaults[col.Name] = null;
                            notes.Add($"{col.Name}: sequence default ({col.DefaultValue}) left NULL so no sequence value is consumed.");
                        }
                        else
                        {
                            var defRes = await session.ExecuteAsync($"select ({col.DefaultValue}) from rdb$database", cancellationToken: cancellationToken);
                            defaults[col.Name] = defRes.Rows.Count > 0 ? RowText(defRes.Rows[0][0]) : null;
                        }
                    }
                    else
                    {
                        defaults[col.Name] = null;
                    }
                }

                if (dml.SelectSql is not null)
                {
                    var res = await session.ExecuteAsync(dml.SelectSql, maxRows: MaxRows, cancellationToken: cancellationToken);
                    var count = Math.Min(res.Rows.Count, MaxRows);
                    for (var r = 0; r < count; r++)
                    {
                        var newRow = new Dictionary<string, string?>(defaults, StringComparer.Ordinal);
                        for (var c = 0; c < targetCols.Count && c < res.Rows[r].Length; c++)
                            newRow[targetCols[c]] = RowText(res.Rows[r][c]);
                        rows.Add(new PlannedTriggerRow($"Row {r + 1}: {Summarize(newRow)}", new Dictionary<string, string?>(StringComparer.Ordinal), newRow));
                    }
                }
                else
                {
                    if (dml.Expressions.Count != targetCols.Count)
                        throw new FormatException($"INSERT specifies {targetCols.Count} columns but {dml.Expressions.Count} values.");
                    var res = await session.ExecuteAsync(
                        $"select {string.Join(", ", dml.Expressions)} from rdb$database",
                        cancellationToken: cancellationToken);
                    var newRow = new Dictionary<string, string?>(defaults, StringComparer.Ordinal);
                    if (res.Rows.Count > 0)
                    {
                        for (var c = 0; c < targetCols.Count && c < res.Rows[0].Length; c++)
                            newRow[targetCols[c]] = RowText(res.Rows[0][c]);
                    }
                    rows.Add(new PlannedTriggerRow($"Insert: {Summarize(newRow)}", new Dictionary<string, string?>(StringComparer.Ordinal), newRow));
                }
                break;
            }
        }

        return new DmlPlanResult(rows, notes);
    }

    private static ParsedDml ParseUpdate(string sql, List<SqlToken> tokens)
    {
        if (tokens.Count < 4)
            throw new FormatException("Incomplete UPDATE statement.");
        var table = PsqlExpressions.Normalize(sql, tokens[1]);
        var i = 2;
        string? alias = null;
        if (Word(sql, tokens, i) == "AS")
        {
            i++;
            alias = PsqlExpressions.Normalize(sql, tokens[i++]);
        }
        else if (i < tokens.Count && Word(sql, tokens, i) != "SET")
        {
            alias = PsqlExpressions.Normalize(sql, tokens[i++]);
        }
        if (Word(sql, tokens, i) != "SET")
            throw new FormatException("SET expected in UPDATE statement.");
        i++;

        var whereIdx = FindTopLevelKeyword(sql, tokens, i, "WHERE");
        var setEnd = whereIdx >= 0 ? whereIdx : tokens.Count;
        var columns = new List<string>();
        var expressions = new List<string>();
        foreach (var (a, b) in SplitCommas(sql, tokens, i, setEnd))
        {
            var eq = -1;
            var depth = 0;
            for (var k = a; k < b; k++)
            {
                if (IsOp(sql, tokens, k, '(')) depth++;
                else if (IsOp(sql, tokens, k, ')')) depth--;
                else if (depth == 0 && IsOp(sql, tokens, k, '='))
                {
                    eq = k;
                    break;
                }
            }
            if (eq <= a || eq + 1 >= b)
                throw new FormatException("Invalid assignment in UPDATE SET clause.");
            columns.Add(PsqlExpressions.Normalize(sql, tokens[eq - 1]));
            expressions.Add(sql[tokens[eq + 1].Start..tokens[b - 1].End]);
        }

        var where = whereIdx >= 0 && whereIdx + 1 < tokens.Count
            ? sql[tokens[whereIdx + 1].Start..tokens[^1].End]
            : null;
        return new ParsedDml(DmlKind.Update, table, alias, columns, expressions, null, where);
    }

    private static ParsedDml ParseDelete(string sql, List<SqlToken> tokens)
    {
        if (tokens.Count < 3 || Word(sql, tokens, 1) != "FROM")
            throw new FormatException("DELETE FROM <table> expected.");
        var table = PsqlExpressions.Normalize(sql, tokens[2]);
        var i = 3;
        string? alias = null;
        if (i < tokens.Count && Word(sql, tokens, i) == "AS")
        {
            i++;
            alias = PsqlExpressions.Normalize(sql, tokens[i++]);
        }
        else if (i < tokens.Count && Word(sql, tokens, i) != "WHERE")
        {
            alias = PsqlExpressions.Normalize(sql, tokens[i++]);
        }
        var whereIdx = FindTopLevelKeyword(sql, tokens, i, "WHERE");
        var where = whereIdx >= 0 && whereIdx + 1 < tokens.Count
            ? sql[tokens[whereIdx + 1].Start..tokens[^1].End]
            : null;
        return new ParsedDml(DmlKind.Delete, table, alias, [], [], null, where);
    }

    private static ParsedDml ParseInsert(string sql, List<SqlToken> tokens)
    {
        if (tokens.Count < 4 || Word(sql, tokens, 1) != "INTO")
            throw new FormatException("INSERT INTO <table> expected.");
        var table = PsqlExpressions.Normalize(sql, tokens[2]);
        var i = 3;
        var columns = new List<string>();
        if (IsOp(sql, tokens, i, '('))
        {
            var close = MatchParen(sql, tokens, i);
            foreach (var (a, b) in SplitCommas(sql, tokens, i + 1, close))
            {
                if (a < b)
                    columns.Add(PsqlExpressions.Normalize(sql, tokens[a]));
            }
            i = close + 1;
        }

        if (i >= tokens.Count)
            throw new FormatException("VALUES or SELECT expected in INSERT statement.");

        var next = Word(sql, tokens, i);
        if (next == "VALUES")
        {
            i++;
            if (!IsOp(sql, tokens, i, '('))
                throw new FormatException("'(' expected after VALUES.");
            var close = MatchParen(sql, tokens, i);
            var expressions = SplitCommas(sql, tokens, i + 1, close)
                .Where(p => p.From < p.To)
                .Select(p => sql[tokens[p.From].Start..tokens[p.To - 1].End])
                .ToList();
            return new ParsedDml(DmlKind.Insert, table, null, columns, expressions, null, null);
        }
        if (next is "SELECT" or "WITH")
        {
            var selectSql = sql[tokens[i].Start..tokens[^1].End];
            return new ParsedDml(DmlKind.Insert, table, null, columns, [], selectSql, null);
        }
        throw new FormatException("VALUES or SELECT expected in INSERT statement.");
    }

    private static bool ContainsSequenceCall(string expression)
    {
        var tokens = SqlLexer.Tokenize(expression).Where(t => t.Kind != SqlTokenKind.Comment).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            var w = Word(expression, tokens, i);
            if (w == "GEN_ID" && i + 1 < tokens.Count && IsOp(expression, tokens, i + 1, '('))
                return true;
            if (w == "NEXT" && Word(expression, tokens, i + 1) == "VALUE" && Word(expression, tokens, i + 2) == "FOR")
                return true;
        }
        return false;
    }

    private static Dictionary<string, string?> ToDict(IReadOnlyList<ResultColumn> columns, object?[] row)
    {
        var dict = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var i = 0; i < columns.Count && i < row.Length; i++)
            dict[columns[i].Name] = RowText(row[i]);
        return dict;
    }

    private static string Summarize(IReadOnlyDictionary<string, string?> row) =>
        string.Join(", ", row.Take(3).Select(kv => $"{kv.Key}={kv.Value ?? "NULL"}"));

    private static string? RowText(object? value) => value switch
    {
        null or byte[] => null,
        bool b => b ? "true" : "false",
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.ffff", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.ffff", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private static string? Word(string text, List<SqlToken> tokens, int i) =>
        i >= 0 && i < tokens.Count && tokens[i].Kind is SqlTokenKind.Identifier or SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn or SqlTokenKind.Function
            ? SqlLexer.Word(text, tokens[i])
            : null;

    private static bool IsOp(string text, List<SqlToken> tokens, int i, char c) =>
        i >= 0 && i < tokens.Count && tokens[i].Kind == SqlTokenKind.Operator && text[tokens[i].Start] == c;

    private static int MatchParen(string text, List<SqlToken> tokens, int open)
    {
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            if (IsOp(text, tokens, i, '(')) depth++;
            else if (IsOp(text, tokens, i, ')') && --depth == 0)
                return i;
        }
        throw new FormatException("Unbalanced '(' in DML statement.");
    }

    private static int FindTopLevelKeyword(string text, List<SqlToken> tokens, int from, string keyword)
    {
        var depth = 0;
        for (var i = from; i < tokens.Count; i++)
        {
            if (IsOp(text, tokens, i, '(')) depth++;
            else if (IsOp(text, tokens, i, ')')) depth--;
            else if (depth == 0 && Word(text, tokens, i) == keyword)
                return i;
        }
        return -1;
    }

    private static List<(int From, int To)> SplitCommas(string text, List<SqlToken> tokens, int from, int to)
    {
        var parts = new List<(int, int)>();
        var depth = 0;
        var start = from;
        for (var i = from; i < to; i++)
        {
            if (IsOp(text, tokens, i, '(')) depth++;
            else if (IsOp(text, tokens, i, ')')) depth--;
            else if (depth == 0 && IsOp(text, tokens, i, ','))
            {
                parts.Add((start, i));
                start = i + 1;
            }
        }
        if (to > start)
            parts.Add((start, to));
        return parts;
    }
}
