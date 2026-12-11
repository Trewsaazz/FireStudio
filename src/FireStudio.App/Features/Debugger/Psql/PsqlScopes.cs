using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Debugger.Psql;

public enum ScopeVariableKind
{
    Input,
    Output,
    Local,
}

// A name a routine's code can read or assign. TypeText is the declared type as written (null for a trigger's NEW/OLD).
public sealed record ScopeVariable(string Name, string? TypeText, ScopeVariableKind Kind);

// What one routine (one debugger frame) declares: its parameters, RETURNS columns and DECLAREd variables
// (nested blocks' too, in order of appearance), its cursors and the labels of its loops and blocks.
public sealed record RoutineScope(IReadOnlyList<ScopeVariable> Variables, IReadOnlyList<string> Cursors, IReadOnlyList<string> Labels);

public static class PsqlScopes
{
    public static RoutineScope Of(PsqlRoutine routine)
    {
        var text = routine.Source.Text;
        var variables = new List<ScopeVariable>();
        variables.AddRange(routine.Parameters.Select(p => new ScopeVariable(p.Name, text[p.Type.Start..p.Type.End], ScopeVariableKind.Input)));
        variables.AddRange(routine.Returns.Select(p => new ScopeVariable(p.Name, text[p.Type.Start..p.Type.End], ScopeVariableKind.Output)));
        var cursors = new List<string>();
        var labels = new List<string>();
        Declared(routine.Declarations, text, variables, cursors);
        if (routine.Body is { } body)
            Walk(body, text, variables, cursors, labels);
        return new RoutineScope(variables, cursors, labels);
    }

    // Whether a sub-routine's code uses a variable, parameter or cursor of the routines around it (outermost
    // last), by name. It reads every word, so a column with the same name counts too: the answer errs towards
    // "yes". Firebird 5 cannot hoist such a sub-routine out of its routine, so it runs uninstrumented.
    public static bool UsesOuterVariables(PsqlRoutine sub, IEnumerable<PsqlRoutine> enclosing)
    {
        var outer = new HashSet<string>(StringComparer.Ordinal);
        foreach (var routine in enclosing)
        {
            var scope = Of(routine);
            outer.UnionWith(scope.Variables.Select(v => v.Name));
            outer.UnionWith(scope.Cursors);
        }

        var own = Of(sub);
        outer.ExceptWith(own.Variables.Select(v => v.Name));
        outer.ExceptWith(own.Cursors);
        if (outer.Count == 0)
            return false;

        var text = sub.Source.Text;
        var tokens = sub.Source.CodeTokens;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Start < sub.Span.Start || token.End > sub.Span.End)
                continue;
            if (token.Kind is not (SqlTokenKind.Identifier or SqlTokenKind.QuotedIdentifier or SqlTokenKind.Parameter or SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn or SqlTokenKind.Function))
                continue;
            if (i > 0 && tokens[i - 1].Kind == SqlTokenKind.Operator && text[tokens[i - 1].Start] == '.')
                continue; // table.column or NEW.column: the name after a dot is not a variable.

            var name = token.Kind == SqlTokenKind.Parameter ? text[(token.Start + 1)..token.End] : text[token.Start..token.End];
            name = name.Length >= 2 && name[0] == '"' ? name[1..^1].Replace("\"\"", "\"") : name.ToUpperInvariant();
            if (outer.Contains(name))
                return true;
        }
        return false;
    }

    private static void Declared(IEnumerable<PsqlDeclaration> declarations, string text, List<ScopeVariable> variables, List<string> cursors)
    {
        foreach (var declaration in declarations)
        {
            if (declaration is VariableDeclaration v)
                variables.Add(new ScopeVariable(v.Name, text[v.Type.Start..v.Type.End], ScopeVariableKind.Local));
            else if (declaration is CursorDeclaration c)
                cursors.Add(c.Name);
        }
    }

    private static void Walk(PsqlStatement statement, string text, List<ScopeVariable> variables, List<string> cursors, List<string> labels)
    {
        if (statement.Label is { } label)
            labels.Add(label);
        switch (statement)
        {
            case BlockStatement block:
                Declared(block.Declarations, text, variables, cursors);
                foreach (var child in block.Statements)
                    Walk(child, text, variables, cursors, labels);
                foreach (var handler in block.Handlers)
                    Walk(handler.Body, text, variables, cursors, labels);
                break;
            case IfStatement s:
                Walk(s.Then, text, variables, cursors, labels);
                if (s.Else is { } otherwise)
                    Walk(otherwise, text, variables, cursors, labels);
                break;
            case WhileStatement s:
                Walk(s.Body, text, variables, cursors, labels);
                break;
            case ForStatement s:
                if (s.CursorName is { } cursor)
                    cursors.Add(cursor);
                Walk(s.Body, text, variables, cursors, labels);
                break;
            case AutonomousStatement s:
                Walk(s.Body, text, variables, cursors, labels);
                break;
        }
    }
}
