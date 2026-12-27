using System.Text;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;

namespace FireStudio.App.Tests.Features.Debugger;

public sealed class PsqlParserTests
{
    public static TheoryData<string> Names => DebuggerCorpus.Names;

    private static PsqlRoutine Routine(string file) =>
        PsqlParser.ParseCreate(DebuggerCorpus.Get(file).RoutineStatements.Single()).Routines.Single();

    private static IEnumerable<PsqlStatement> Flatten(PsqlStatement statement)
    {
        yield return statement;
        var children = statement switch
        {
            BlockStatement b => b.Statements.Concat(b.Handlers.Select(h => h.Body)),
            IfStatement s => new[] { s.Then, s.Else }.OfType<PsqlStatement>(),
            WhileStatement s => [s.Body],
            ForStatement s => [s.Body],
            AutonomousStatement s => [s.Body],
            _ => [],
        };
        foreach (var child in children.SelectMany(Flatten))
            yield return child;
    }

    private static List<T> All<T>(PsqlRoutine routine) where T : PsqlStatement =>
        [.. Flatten(routine.Body!).OfType<T>()];

    // ---- the corpus ----

    [Fact]
    public void TheCorpusHoldsAtLeastSixtyRoutines()
    {
        var routines = DebuggerCorpus.Files.SelectMany(f => f.RoutineStatements).Sum(s => PsqlParser.ParseCreate(s).Routines.Count);

        Assert.True(routines >= 60, $"Only {routines} routines");
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void EveryCorpusRoutineParses_AndNothingIsLeftOver(string name)
    {
        foreach (var statement in DebuggerCorpus.Get(name).RoutineStatements)
        {
            var create = PsqlParser.ParseCreate(statement);

            Assert.NotEmpty(create.Routines);
            Assert.All(create.Routines, routine => Assert.True(routine.Body is not null || routine.IsExternal));
            Assert.All(create.Routines, routine => Assert.False(string.IsNullOrEmpty(routine.Name)));
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheTokensAndTheGapsBetweenThemGiveBackTheText(string name)
    {
        foreach (var text in DebuggerCorpus.Get(name).Statements)
        {
            var source = new PsqlSource(text);
            var rebuilt = new StringBuilder();
            var position = 0;
            foreach (var token in source.Tokens)
            {
                var gap = text[position..token.Start];
                Assert.True(gap.All(char.IsWhiteSpace), $"Text between tokens that no token covers: '{gap}'");
                rebuilt.Append(gap).Append(text, token.Start, token.Length);
                position = token.End;
            }

            var tail = text[position..];
            Assert.True(tail.All(char.IsWhiteSpace));
            Assert.Equal(text, rebuilt.Append(tail).ToString());
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheSameRoutineWithCrlfLineEndingsHasTheSameStatementsOnTheSameLines(string name)
    {
        foreach (var statement in DebuggerCorpus.Get(name).RoutineStatements)
        {
            var lf = PsqlParser.ParseCreate(statement.Replace("\r\n", "\n"));
            var crlf = PsqlParser.ParseCreate(statement.Replace("\r\n", "\n").Replace("\n", "\r\n"));

            for (var i = 0; i < lf.Routines.Count; i++)
            {
                var a = StatementTable.Build(lf.Routines[i]).Entries.Select(e => (e.Kind, e.Line, e.Column));
                var b = StatementTable.Build(crlf.Routines[i]).Entries.Select(e => (e.Kind, e.Line, e.Column));
                Assert.Equal(a, b);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void EveryStatementSpanStartsWithTheWordsOfItsKind(string name)
    {
        foreach (var statement in DebuggerCorpus.Get(name).RoutineStatements)
        {
            foreach (var routine in PsqlParser.ParseCreate(statement).Routines)
            {
                var text = routine.Source.Text;
                foreach (var entry in StatementTable.Build(routine).Entries)
                {
                    var head = text[entry.Span.Start..Math.Min(entry.Span.End, entry.Span.Start + 20)].ToUpperInvariant();
                    var ok = entry.Kind switch
                    {
                        StatementKind.Assign => !head.StartsWith("BEGIN"),
                        StatementKind.If => head.StartsWith("IF"),
                        StatementKind.While => head.StartsWith("WHILE"),
                        StatementKind.ForSelect or StatementKind.ForExecuteStatement => head.StartsWith("FOR"),
                        StatementKind.Select => head.StartsWith("SELECT") || head.StartsWith("WITH"),
                        StatementKind.Insert => head.StartsWith("INSERT"),
                        StatementKind.Update or StatementKind.UpdateOrInsert => head.StartsWith("UPDATE"),
                        StatementKind.Delete => head.StartsWith("DELETE"),
                        StatementKind.Merge => head.StartsWith("MERGE"),
                        StatementKind.ExecuteProcedure => head.StartsWith("EXECUTE PROCEDURE"),
                        StatementKind.ExecuteStatement => head.StartsWith("EXECUTE STATEMENT"),
                        StatementKind.Suspend => head.StartsWith("SUSPEND"),
                        StatementKind.Exit => head.StartsWith("EXIT"),
                        StatementKind.Leave => head.StartsWith("LEAVE"),
                        StatementKind.Continue => head.StartsWith("CONTINUE"),
                        StatementKind.Return => head.StartsWith("RETURN"),
                        StatementKind.Exception => head.StartsWith("EXCEPTION"),
                        StatementKind.PostEvent => head.StartsWith("POST_EVENT"),
                        StatementKind.Open => head.StartsWith("OPEN"),
                        StatementKind.Fetch => head.StartsWith("FETCH"),
                        StatementKind.Close => head.StartsWith("CLOSE"),
                        StatementKind.Autonomous => head.StartsWith("IN AUTONOMOUS"),
                        StatementKind.Handler => head.StartsWith("WHEN"),
                        StatementKind.End => head.StartsWith("END"),
                        _ => true,
                    };

                    Assert.True(ok, $"{entry.Kind} entry {entry.Id} of {routine.Name} starts with '{head}'");
                    Assert.False(text[entry.Span.Start..entry.Span.End].EndsWith(';'), $"Entry {entry.Id} of {routine.Name} ends with a semicolon");
                }
            }
        }
    }

    // ---- golden tables ----

    [Fact]
    public void TheStatementTableOfAProcedureBody_IsTheGoldenOne()
    {
        var routine = PsqlParser.ParseBody(
            "declare variable rate numeric(5,4);\nbegin\n  select cast(price / 100 as numeric(5,4)) from items where id = 1 into :rate;\n  total = amount * (1 + rate);\n  suspend;\nend");

        var table = StatementTable.Build(routine);

        Assert.Equal(
            [(1, StatementKind.Select, 3, 3), (2, StatementKind.Assign, 4, 3), (3, StatementKind.Suspend, 5, 3), (4, StatementKind.End, 6, 1)],
            table.Entries.Select(e => (e.Id, e.Kind, e.Line, e.Column)));
        Assert.Equal("total = amount * (1 + rate)", routine.Source.TextOf(table.ById(2)!.Span));
        Assert.Equal("select cast(price / 100 as numeric(5,4)) from items where id = 1 into :rate", routine.Source.TextOf(table.ById(1)!.Span));
    }

    [Fact]
    public void AHandlerAndItsBody_AreEntriesOfTheirOwn_WithTheHandlerAsParent()
    {
        var table = StatementTable.Build(Routine("032-when-any"));

        Assert.Equal(
            [StatementKind.Assign, StatementKind.Assign, StatementKind.Handler, StatementKind.Assign, StatementKind.Assign, StatementKind.Suspend, StatementKind.End],
            table.Entries.Select(e => e.Kind));
        Assert.Equal(3, table.Entries[3].ParentId);
        Assert.Equal(3, table.Entries[4].ParentId);
        Assert.Null(table.Entries[5].ParentId);
    }

    [Fact]
    public void ANestedStatement_HasItsEnclosingStatementAsParent_AndLoopsAndBranchesAreOneEntryEach()
    {
        var table = StatementTable.Build(Routine("008-while-leave"));

        Assert.Equal(
            [StatementKind.Assign, StatementKind.While, StatementKind.Assign, StatementKind.If, StatementKind.Leave, StatementKind.Suspend, StatementKind.End],
            table.Entries.Select(e => e.Kind));
        Assert.Equal([null, null, 2, 2, 4, null, null], table.Entries.Select(e => e.ParentId));
    }

    [Fact]
    public void SubRoutinesAreTableRowsAfterTheMainBody_WithTheirRoutinePath()
    {
        var routine = Routine("065-subroutine-procedure");

        var table = StatementTable.Build(routine);

        Assert.Equal(["", "", "", "DOUBLE_IT", "DOUBLE_IT", "DOUBLE_IT"], table.Entries.Select(e => e.Routine));
        Assert.Equal([StatementKind.ForSelect, StatementKind.Suspend, StatementKind.End, StatementKind.Assign, StatementKind.Suspend, StatementKind.End], table.Entries.Select(e => e.Kind));
    }

    [Fact]
    public void ABreakpointOnALine_LandsOnTheFirstStatementThere_OrTheNextOneBelow()
    {
        var routine = PsqlParser.ParseBody("begin\n\n  a = 1;\n\n  -- comment\n  b = 2;\nend");
        var table = StatementTable.Build(routine);

        Assert.Equal(3, table.ForBreakpointAtLine(routine.Source, 1)!.Line);
        Assert.Equal(3, table.ForBreakpointAtLine(routine.Source, 3)!.Line);
        Assert.Equal(6, table.ForBreakpointAtLine(routine.Source, 4)!.Line);
        Assert.Null(table.ForBreakpointAtLine(routine.Source, 7)); // Only the END is left, and it is no target.
    }

    [Fact]
    public void TheInnermostEntryAtAnOffset_IsTheNestedStatement()
    {
        var text = "begin\n  while (a < 3) do\n    a = a + 1;\nend";
        var routine = PsqlParser.ParseBody(text);
        var table = StatementTable.Build(routine);

        Assert.Equal(StatementKind.Assign, table.Innermost(routine.Source, text.IndexOf("a + 1", StringComparison.Ordinal))!.Kind);
        Assert.Equal(StatementKind.While, table.Innermost(routine.Source, text.IndexOf("(a < 3)", StringComparison.Ordinal))!.Kind);
    }

    [Fact]
    public void AnEntryCarriesItsSource_AndSeveralFramesAreNumberedOneAfterTheOther()
    {
        var first = PsqlParser.ParseBody("begin\n  a = 1;\nend");
        var second = PsqlParser.ParseBody("begin\n  suspend;\n  exit;\nend");

        var table = StatementTable.Build([("MAIN", first), ("CALLEE", second)]);

        Assert.Equal([1, 2, 3, 4, 5], table.Entries.Select(e => e.Id));
        Assert.Equal(["MAIN", "MAIN", "CALLEE", "CALLEE", "CALLEE"], table.Entries.Select(e => e.Routine));
        Assert.Same(second.Source, table.ById(4)!.Source);
        Assert.Equal(StatementKind.Exit, table.ById(4)!.Kind);
        Assert.Equal(StatementKind.Assign, table.ForBreakpointAtLine(first.Source, 2)!.Kind);
        Assert.Equal(StatementKind.Suspend, table.ForBreakpointAtLine(second.Source, 2)!.Kind);
        Assert.Equal(3, table.StartingOnLine(second.Source, 2).Single().Id);
        Assert.Null(table.Innermost(first.Source, first.Source.Text.Length + 5));
    }

    // ---- what the parser pulls out of the text ----

    [Fact]
    public void SelectInto_InsertReturning_UpdateReturning_GiveTheirTargets()
    {
        var select = All<SqlStatement>(Routine("019-select-into")).Single();
        var insert = All<SqlStatement>(Routine("021-insert-returning")).Single();
        var update = All<SqlStatement>(Routine("022-update-returning")).Single();
        var notReturning = All<SqlStatement>(Routine("025-update-or-insert")).Single();

        Assert.Equal(StatementKind.Select, select.Kind);
        Assert.Equal(["NAME", "PRICE"], select.Into.Select(t => t.Name));
        Assert.Equal(["NEW_ID"], insert.Into.Select(t => t.Name));
        Assert.Equal(["OLD_PRICE", "NEW_PRICE"], update.Into.Select(t => t.Name));
        Assert.Equal(StatementKind.UpdateOrInsert, notReturning.Kind);
        Assert.Empty(notReturning.Into);
    }

    [Fact]
    public void ForSelect_ForExecuteStatement_AndAsCursor_AreTold()
    {
        var plain = All<ForStatement>(Routine("016-for-select")).Single();
        var cursor = All<ForStatement>(Routine("018-for-select-as-cursor")).Single();
        var dynamic = All<ForStatement>(Routine("050-for-execute-statement")).Single();

        Assert.False(plain.IsExecuteStatement);
        Assert.Equal(["ID", "NAME"], plain.Into.Select(t => t.Name));
        Assert.StartsWith("select id, name from items", Routine("016-for-select").Source.TextOf(plain.Sql));
        Assert.DoesNotContain("into", Routine("016-for-select").Source.TextOf(plain.Sql), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("C", cursor.CursorName);
        Assert.Empty(cursor.Into);
        Assert.True(dynamic.IsExecuteStatement);
        Assert.Equal(StatementKind.ForExecuteStatement, dynamic.Kind);
        Assert.Equal(["ID", "NAME"], dynamic.Into.Select(t => t.Name));
    }

    [Fact]
    public void ExecuteProcedure_GivesNameArgumentsAndReturnedValues_WithAndWithoutParentheses()
    {
        var withParens = All<ExecuteProcedureStatement>(Routine("043-execute-procedure")).Single();
        var bare = All<ExecuteProcedureStatement>(Routine("044-execute-procedure-no-parens")).Single();

        Assert.Equal("HELPER_EXEC", withParens.Name);
        Assert.True(withParens.Parenthesised);
        Assert.Equal(":n", Routine("043-execute-procedure").Source.TextOf(withParens.Arguments.Single()));
        Assert.Equal(["R"], withParens.Returning.Select(t => t.Name));
        Assert.False(bare.Parenthesised);
        Assert.Equal(":n", Routine("044-execute-procedure-no-parens").Source.TextOf(bare.Arguments.Single()));
        Assert.Equal(["R"], bare.Returning.Select(t => t.Name));
    }

    [Fact]
    public void ExecuteStatement_KnowsItsTargetsAndItsFlags()
    {
        var plain = All<ExecuteStatementStatement>(Routine("048-execute-statement")).Single();
        var into = All<ExecuteStatementStatement>(Routine("049-execute-statement-into")).Single();
        var routine = PsqlParser.ParseBody("begin execute statement 'x' on external 'db' with autonomous transaction into :a; end");
        var flags = All<ExecuteStatementStatement>(routine).Single();

        Assert.Empty(plain.Into);
        Assert.Equal(["N"], into.Into.Select(t => t.Name));
        Assert.True(flags.OnExternal);
        Assert.True(flags.Autonomous);
        Assert.False(plain.OnExternal);
    }

    [Fact]
    public void LoopLabels_AndLeaveContinueTargets_AreKept()
    {
        var routine = Routine("010-labelled-loops");

        var whiles = All<WhileStatement>(routine);
        var jumps = All<SimpleStatement>(routine).Where(s => s.Kind is StatementKind.Leave or StatementKind.Continue).ToList();

        Assert.Equal(["LP_O", "LP_I"], whiles.Select(w => w.Label));
        Assert.Equal(["LP_I", "LP_O", "LP_O"], jumps.Select(j => j.Name));
        Assert.Equal(["LP_O", "LP_I"], PsqlScopes.Of(routine).Labels);
    }

    [Fact]
    public void Handlers_KeepTheirConditions_AndAnyIsTold()
    {
        var any = All<BlockStatement>(Routine("032-when-any")).SelectMany(b => b.Handlers).Single();
        var codes = All<BlockStatement>(Routine("033-when-gdscode")).SelectMany(b => b.Handlers).Single();

        Assert.True(any.IsAny);
        Assert.False(codes.IsAny);
        Assert.Equal("gdscode unique_key_violation, gdscode no_dup", Routine("033-when-gdscode").Source.TextOf(codes.Conditions));
    }

    [Fact]
    public void ACaseExpression_DoesNotEndTheStatement()
    {
        var withCase = All<AssignStatement>(Routine("011-case-searched")).Single();

        Assert.StartsWith("case when n < 10", Routine("011-case-searched").Source.TextOf(withCase.Value));
        Assert.EndsWith("else 'large' end", Routine("011-case-searched").Source.TextOf(withCase.Value));
    }

    [Fact]
    public void ADotTarget_IsQualified_AndQuotedNamesLoseTheirQuotes()
    {
        var trigger = Routine("073-trigger-before-insert");
        var quoted = Routine("060-quoted-identifiers");

        var qualified = All<AssignStatement>(trigger).Select(a => (a.Target.Qualifier, a.Target.Name)).ToList();

        Assert.Equal([("NEW", "PRICE"), ("NEW", "NAME")], qualified);
        Assert.Equal("Mixed Case", quoted.Name);
        Assert.Equal(["Input Value"], quoted.Parameters.Select(p => p.Name));
        Assert.Equal(["My Var", "Output Value"], All<AssignStatement>(quoted).Select(a => a.Target.Name));
    }

    [Fact]
    public void ParametersReturnsAndDeclarations_AreRead()
    {
        var routine = Routine("054-declarations");
        var text = routine.Source.Text;

        var variables = routine.Declarations.OfType<VariableDeclaration>().ToList();

        Assert.Equal(["A", "B", "C", "D", "E"], routine.Returns.Select(r => r.Name));
        Assert.Equal("type of column items.name", text[routine.Returns[3].Type.Start..routine.Returns[3].Type.End]);
        Assert.Equal(["V1", "V2", "V3", "V4", "V5", "V6"], variables.Select(v => v.Name));
        Assert.True(variables[1].NotNull);
        Assert.Equal("'x'", text[variables[1].Default!.Value.Start..variables[1].Default!.Value.End]);
        Assert.Null(variables[5].Default);
        Assert.Equal("numeric(18,4)", text[variables[5].Type.Start..variables[5].Type.End]);
    }

    [Fact]
    public void FunctionHeaders_GiveTheReturnTypeAndTheDefaults()
    {
        var routine = Routine("069-function-defaults");
        var text = routine.Source.Text;

        Assert.Equal(PsqlRoutineKind.Function, routine.Kind);
        Assert.Equal(["S", "WIDTH", "FILL"], routine.Parameters.Select(p => p.Name));
        Assert.Equal("6", text[routine.Parameters[1].Default!.Value.Start..routine.Parameters[1].Default!.Value.End]);
        Assert.Equal("'*'", text[routine.Parameters[2].Default!.Value.Start..routine.Parameters[2].Default!.Value.End]);
        Assert.Equal("varchar(40)", text[routine.ReturnType!.Value.Start..routine.ReturnType!.Value.End]);
        Assert.Equal("boolean", Routine("070-function-deterministic").Source.TextOf(Routine("070-function-deterministic").ReturnType!.Value));
    }

    [Fact]
    public void CursorsAreDeclared_WithScroll()
    {
        var scroll = Routine("040-scroll-cursor").Declarations.OfType<CursorDeclaration>().Single();
        var plain = Routine("042-cursor-using-a-parameter").Declarations.OfType<CursorDeclaration>().Single();

        Assert.True(scroll.Scroll);
        Assert.False(plain.Scroll);
        Assert.Equal("select name from items where category = :cat order by id", Routine("042-cursor-using-a-parameter").Source.TextOf(plain.Select));
        Assert.Equal(["OPEN", "FETCH", "CLOSE"], All<CursorStatement>(Routine("042-cursor-using-a-parameter")).Select(c => c.Kind.ToString().ToUpperInvariant()));
        Assert.Equal("C", All<CursorStatement>(Routine("039-explicit-cursor")).First(c => c.Kind == StatementKind.Fetch).CursorName);
    }

    [Fact]
    public void SubRoutines_AreParsedWithTheirBodies_AndPackageBodiesHoldTheirRoutines()
    {
        var withSub = Routine("065-subroutine-procedure");
        var nested = PsqlParser.ParseBody("declare procedure outer_sub as declare procedure inner_sub as begin end begin end begin end");
        var package = PsqlParser.ParseCreate(DebuggerCorpus.Get("081-package").RoutineStatements.Single());

        Assert.Equal(["DOUBLE_IT"], withSub.SubRoutines.Select(s => s.Name));
        Assert.NotNull(withSub.SubRoutines.Single().Body);
        Assert.Equal(["INNER_SUB"], nested.SubRoutines.Single().SubRoutines.Select(s => s.Name)); // Firebird refuses this; the instrumenter will too.
        Assert.Equal(["INC", "INC_TWICE"], Routine("082-fb5-sibling-subroutines").SubRoutines.Select(s => s.Name));
        Assert.Equal(PsqlCreateKind.PackageBody, package.Kind);
        Assert.Equal("PKG_MATH", package.Name);
        Assert.Equal(["HELPER", "TRIPLE", "SQUARES"], package.Routines.Select(r => r.Name));
        Assert.Equal([PsqlRoutineKind.Function, PsqlRoutineKind.Function, PsqlRoutineKind.Procedure], package.Routines.Select(r => r.Kind));
    }

    [Fact]
    public void TriggersAndAnExternalRoutine_AreParsed()
    {
        var trigger = PsqlParser.ParseCreate(DebuggerCorpus.Get("076-trigger-all-events").RoutineStatements.Single());
        var ddl = PsqlParser.ParseCreate(DebuggerCorpus.Get("080-trigger-ddl").RoutineStatements.Single());
        var external = PsqlParser.ParseCreate("create procedure ext (a integer) returns (b integer) external name 'udr!ext' engine udr").Routines.Single();

        Assert.Equal(PsqlCreateKind.Trigger, trigger.Kind);
        Assert.Equal("ITEMS_BIUD", trigger.Name);
        Assert.Equal(3, All<IfStatement>(trigger.Routines.Single()).Count);
        Assert.Equal(PsqlRoutineKind.Trigger, ddl.Routines.Single().Kind);
        Assert.True(external.IsExternal);
        Assert.Null(external.Body);
    }

    [Fact]
    public void PsqlExpressions_FindsJoinOnAndQuotedCalls_AndPackagedProcedureSelect()
    {
        var joinSource = new PsqlSource("select a.id from a join b on my_fn(a.id) = b.id and \"QuotedFn\"(b.id) > 0 and pkg.calc(a.x) = 1");
        var calls = PsqlExpressions.FindCalls(joinSource, new TextSpan(0, joinSource.Text.Length));
        Assert.Equal([(null, "MY_FN"), (null, "QuotedFn"), ("PKG", "CALC")], calls.Select(c => (c.Qualifier, c.Name)));

        var pkgCallSource = new PsqlSource("pkg_math.triple(4)");
        var single = PsqlExpressions.SingleCall(pkgCallSource, new TextSpan(0, pkgCallSource.Text.Length));
        Assert.NotNull(single);
        Assert.Equal("PKG_MATH", single.Qualifier);
        Assert.Equal("TRIPLE", single.Name);

        var procSource = new PsqlSource("select i, sq from pkg_math.squares(:n)");
        var selected = PsqlExpressions.SelectFromProcedure(procSource, new TextSpan(0, procSource.Text.Length));
        Assert.NotNull(selected);
        Assert.Equal("PKG_MATH", selected.Package);
        Assert.Equal("SQUARES", selected.Procedure);
        Assert.Single(selected.Arguments);
    }

    // ---- positioned errors ----

    [Theory]
    [InlineData("begin foo bar; end", true, 1, "foo")]
    [InlineData("begin\n  a = 1;\n  execute block returns (x integer) as begin end;\nend", true, 3, "EXECUTE BLOCK")]
    [InlineData("begin\n  for a in b do c = 1;\nend", true, 2, "FOR")]
    [InlineData("begin\n  select a from t into :x, 1;\nend", true, 2, "INTO")]
    [InlineData("begin\n  a = 1;\n", false, 3, "END expected")]
    [InlineData("begin\n  if (a then b = 1;\nend", false, 2, "Unbalanced")]
    [InlineData("begin\n  while (a < 1)\n    b = 1;\nend", false, 3, "DO expected")]
    [InlineData("", false, 1, "BEGIN expected")]
    [InlineData("begin end end", false, 1, "Unexpected text")]
    public void AConstructItCannotReadIsAPositionedError(string text, bool unsupported, int line, string mentions)
    {
        var error = Assert.Throws<PsqlSyntaxException>(() => PsqlParser.ParseBody(text));

        Assert.Equal(unsupported, error.Unsupported);
        Assert.Equal(line, error.Line);
        Assert.Contains(mentions, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(unsupported, error.Message.StartsWith("FireStudio cannot debug this construct yet:"));
        Assert.True(error.Offset >= 0 && error.Offset <= text.Length);
    }

    [Fact]
    public void ASubRoutineInAFunctionCreate_AndATriggerWithoutAs_AreErrorsNotCrashes()
    {
        Assert.Throws<PsqlSyntaxException>(() => PsqlParser.ParseCreate("create trigger t for x active before insert"));
        Assert.Throws<PsqlSyntaxException>(() => PsqlParser.ParseCreate("create table t (a integer)"));
        Assert.Throws<PsqlSyntaxException>(() => PsqlParser.ParseCreate("create procedure p as begin"));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TextCutOffAnywhere_ParsesOrFailsWithAPositionedError_NeverCrashes(string name)
    {
        foreach (var statement in DebuggerCorpus.Get(name).RoutineStatements)
        {
            for (var cut = 0; cut < statement.Length; cut += 3)
            {
                var text = statement[..cut];
                try
                {
                    PsqlParser.ParseCreate(text);
                }
                catch (PsqlSyntaxException error)
                {
                    Assert.InRange(error.Offset, 0, text.Length);
                    Assert.True(error.Line >= 1 && error.Column >= 1);
                }

                try
                {
                    PsqlParser.ParseBody(text);
                }
                catch (PsqlSyntaxException error)
                {
                    Assert.InRange(error.Offset, 0, text.Length);
                }
            }
        }
    }

    [Theory]
    [InlineData("begin a = ; end")]
    [InlineData("begin ) end")]
    [InlineData("begin ( end")]
    [InlineData("begin for select a from t into")]
    [InlineData("begin fetch c into ; end")]
    [InlineData("declare variable ; begin end")]
    [InlineData("declare c cursor for (select 1")]
    [InlineData("begin when any do end")]
    [InlineData("begin execute procedure ; end")]
    [InlineData("begin :")]
    [InlineData("begin 'unterminated")]
    [InlineData("begin /* unterminated comment")]
    public void BrokenText_IsAPositionedError(string text) =>
        Assert.ThrowsAny<PsqlSyntaxException>(() => PsqlParser.ParseBody(text));

    // ---- calls ----

    [Fact]
    public void CallsInAnExpression_AreFoundWithTheirArguments_BuiltInsAreNot()
    {
        var routine = Routine("066-subroutine-function");
        var assign = All<AssignStatement>(routine).Single();

        var calls = PsqlExpressions.FindCalls(routine.Source, assign.Value);

        Assert.Equal(["TRIPLE", "TRIPLE"], calls.Select(c => c.Name));
        Assert.Equal(["n", "1"], calls.Select(c => routine.Source.TextOf(c.Arguments.Single())));
        Assert.Null(PsqlExpressions.SingleCall(routine.Source, assign.Value)); // two calls and a '+'
    }

    [Fact]
    public void AnExpressionThatIsOneCall_IsSingle_NestedCallsAreListed_AndBuiltInsAreNotCalls()
    {
        var routine = Routine("072-function-calls-function");
        var ret = All<SimpleStatement>(routine).Single(s => s.Kind == StatementKind.Return);

        var single = PsqlExpressions.SingleCall(routine.Source, ret.Args);

        Assert.Equal("ADD_TWO", single!.Name);
        Assert.Equal("add_two(n)", routine.Source.TextOf(single.Arguments.Single()));
        Assert.Equal(2, PsqlExpressions.FindCalls(routine.Source, ret.Args).Count);

        var builtIn = PsqlParser.ParseBody("begin a = upper(b) || coalesce(c, 'x'); end");
        Assert.Empty(PsqlExpressions.FindCalls(builtIn.Source, All<AssignStatement>(builtIn).Single().Value));
    }

    [Fact]
    public void APackageQualifiedCall_KeepsItsPackage()
    {
        var routine = PsqlParser.ParseBody("begin a = pkg_math.triple(4) + 1; end");
        var assign = All<AssignStatement>(routine).Single();

        var call = PsqlExpressions.FindCalls(routine.Source, assign.Value).Single();

        Assert.Equal("PKG_MATH", call.Qualifier);
        Assert.Equal("TRIPLE", call.Name);
        Assert.Equal("pkg_math.triple(4)", routine.Source.TextOf(call.Span));
        Assert.Null(PsqlExpressions.SingleCall(routine.Source, assign.Value));
    }

    // ---- scopes ----

    [Fact]
    public void AScope_ListsParametersOutputsLocalsAndCursors()
    {
        var scope = PsqlScopes.Of(Routine("017-for-select-body"));

        Assert.Equal([("TOTAL", ScopeVariableKind.Output), ("P", ScopeVariableKind.Local), ("Q", ScopeVariableKind.Local)], scope.Variables.Select(v => (v.Name, v.Kind)));
        Assert.Equal("numeric(9,2)", scope.Variables[1].TypeText);
        Assert.Equal(["C"], PsqlScopes.Of(Routine("039-explicit-cursor")).Cursors);
        Assert.Equal([("N", ScopeVariableKind.Input), ("R", ScopeVariableKind.Output)], PsqlScopes.Of(Routine("066-subroutine-function")).Variables.Select(v => (v.Name, v.Kind)));
    }

    [Fact]
    public void ASubRoutineUsingTheRoutinesVariables_IsFlagged_OneThatDoesNotIsNot()
    {
        var clean = Routine("065-subroutine-procedure");
        var uses = PsqlParser.ParseBody(
            "declare variable base integer = 10;\ndeclare function add_base (x integer) returns integer as begin return x + base; end\nbegin\n  r = add_base(1);\nend");
        var shadow = PsqlParser.ParseBody(
            "declare variable base integer = 10;\ndeclare function add_own (x integer) returns integer as declare variable base integer = 1; begin return x + base; end\nbegin\n  r = add_own(1);\nend");
        var column = PsqlParser.ParseBody(
            "declare variable n integer;\ndeclare function f (x integer) returns integer as begin return (select t.n from t where t.id = :x); end\nbegin\n  r = f(1);\nend");

        Assert.False(PsqlScopes.UsesOuterVariables(clean.SubRoutines.Single(), [clean]));
        Assert.True(PsqlScopes.UsesOuterVariables(uses.SubRoutines.Single(), [uses]));
        Assert.False(PsqlScopes.UsesOuterVariables(shadow.SubRoutines.Single(), [shadow]));
        Assert.False(PsqlScopes.UsesOuterVariables(column.SubRoutines.Single(), [column])); // "t.n" is a column, not the variable
    }

    // ---- side effects ----

    [Fact]
    public void SideEffects_AreFoundByKind()
    {
        Assert.Equal([SideEffectKind.Generator, SideEffectKind.Generator], SideEffectScanner.Scan(Routine("053-generators")).Select(s => s.Kind));
        Assert.Equal(["seq_a", "seq_b"], SideEffectScanner.Scan(Routine("053-generators")).Select(x => x.Detail.ToLowerInvariant()));
        Assert.Equal([SideEffectKind.AutonomousTransaction], SideEffectScanner.Scan(Routine("051-autonomous-transaction")).Select(s => s.Kind));
        Assert.Equal([SideEffectKind.PostEvent], SideEffectScanner.Scan(Routine("052-post-event")).Select(s => s.Kind));
        Assert.Empty(SideEffectScanner.Scan(Routine("048-execute-statement")));
        Assert.Empty(SideEffectScanner.Scan(Routine("007-while-sum")));
    }

    [Fact]
    public void DynamicSql_WarnsForVariablesAndConcatenationButNotSingleLiterals()
    {
        var routine = PsqlParser.ParseBody("""
            begin
              execute statement :s;
              execute statement ('select ' || :s);
              execute statement 'select 1';
              execute statement ('select 1');
            end
            """);
        Assert.Equal([SideEffectKind.ExecuteStatementDynamic, SideEffectKind.ExecuteStatementDynamic],
            SideEffectScanner.Scan(routine).Select(f => f.Kind));
    }

    [Fact]
    public void InsertTargets_ExcludeUpdatesAndDeletesAndPreserveQuotedNames()
    {
        var routine = PsqlParser.ParseBody("""
            begin
              update t set x = 1;
              delete from t;
              update or insert into "Target" (x) values (1);
            end
            """);
        var inserts = new HashSet<string>();
        Assert.Equal(["T", "Target"], SideEffectScanner.FindWrittenTables(routine, inserts));
        Assert.Equal("Target", Assert.Single(inserts));
    }

    [Fact]
    public void ExecuteStatementFlagsAndDdlLiterals_AreFound()
    {
        var routine = PsqlParser.ParseBody(
            "begin\n  execute statement 'create table x (a integer)';\n  execute statement 'select 1 from rdb$database' on external 'db' into :a;\n"
            + "  execute statement 'update t set a = 1' with autonomous transaction;\n  execute statement 'select 1 from rdb$database' into :a;\nend");

        var kinds = SideEffectScanner.Scan(routine).Select(s => s.Kind).ToList();

        Assert.Equal([SideEffectKind.ExecuteStatementDdl, SideEffectKind.ExecuteStatementExternal, SideEffectKind.ExecuteStatementAutonomous], kinds);
    }

    [Fact]
    public void GenIdWithAStepOfZero_OnlyReads_AndSideEffectsInSubRoutinesCount()
    {
        var reads = PsqlParser.ParseBody("begin a = gen_id(g, 0); end");
        var writes = PsqlParser.ParseBody("begin a = gen_id(g, 1); end");
        var inSub = PsqlParser.ParseBody("declare procedure p as begin in autonomous transaction do insert into t values (1); end begin end");

        Assert.Empty(SideEffectScanner.Scan(reads));
        Assert.Single(SideEffectScanner.Scan(writes));
        Assert.Equal(SideEffectKind.AutonomousTransaction, SideEffectScanner.Scan(inSub).Single().Kind);
    }
}
