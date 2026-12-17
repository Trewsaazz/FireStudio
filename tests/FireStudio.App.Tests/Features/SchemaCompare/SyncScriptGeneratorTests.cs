using FireStudio.App.Features.SchemaCompare;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.SchemaCompare;

public sealed class SyncScriptGeneratorTests
{
    [Fact]
    public void Generate_OrdersDropsCreatesStubsPackageBodyAndForeignKeys()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "source",
            OdsMajor = 13,
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["CHILD"] = new(new TableDefinition
                {
                    Name = "CHILD",
                    PrimaryKeyName = "PK_CHILD",
                    PrimaryKey = ["ID"],
                    Columns =
                    [
                        new() { Name = "ID", DataType = "INTEGER", NotNull = true },
                        new() { Name = "PARENT_ID", DataType = "INTEGER" },
                    ],
                    ForeignKeys =
                    [
                        new()
                        {
                            Name = "FK_CHILD_PARENT",
                            Columns = ["PARENT_ID"],
                            ReferencedTable = "PARENT",
                            ReferencedColumns = ["ID"],
                            OnUpdate = "NO ACTION",
                            OnDelete = "CASCADE",
                        },
                    ],
                }, []),
                ["PARENT"] = new(new TableDefinition
                {
                    Name = "PARENT",
                    PrimaryKeyName = "PK_PARENT",
                    PrimaryKey = ["ID"],
                    Columns = [new() { Name = "ID", DataType = "INTEGER", NotNull = true }],
                }, []),
            },
            Procedures = new Dictionary<string, ProcedureDefinition>(StringComparer.Ordinal)
            {
                ["PROC_A"] = new() { Name = "PROC_A", Source = "begin execute procedure PROC_B; end", Inputs = [], Outputs = [] },
                ["PROC_B"] = new() { Name = "PROC_B", Source = "begin end", Inputs = [], Outputs = [] },
            },
            Packages = new Dictionary<string, PackageDefinition>(StringComparer.Ordinal)
            {
                ["PKG_1"] = new()
                {
                    Name = "PKG_1",
                    HeaderSource = "begin procedure hi; end",
                    BodySource = "begin procedure hi as begin end end",
                    Routines = [],
                },
            },
        };

        var target = new DatabaseSchemaSnapshot
        {
            Name = "target",
            OdsMajor = 13,
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["LEGACY_T"] = new(new TableDefinition
                {
                    Name = "LEGACY_T",
                    Columns = [new() { Name = "ID", DataType = "INTEGER" }],
                }, []),
            },
            Triggers = new Dictionary<string, TriggerDefinition>(StringComparer.Ordinal)
            {
                ["TRG_LEGACY"] = new()
                {
                    Name = "TRG_LEGACY",
                    Kind = TriggerKind.Dml,
                    Table = "LEGACY_T",
                    OnInsert = true,
                    Active = true,
                    Source = "begin end",
                },
            },
            Views = new Dictionary<string, ViewDefinition>(StringComparer.Ordinal)
            {
                ["V_BASE"] = new() { Name = "V_BASE", Columns = ["ID"], Source = "select ID from LEGACY_T" },
                ["V_TOP"] = new() { Name = "V_TOP", Columns = ["ID"], Source = "select ID from V_BASE" },
            },
            Packages = new Dictionary<string, PackageDefinition>(StringComparer.Ordinal)
            {
                ["PKG_1"] = new()
                {
                    Name = "PKG_1",
                    HeaderSource = "begin end",
                    BodySource = "begin procedure hi as begin end end",
                    Routines = [],
                },
            },
            Uses = new Dictionary<SchemaObjectKey, IReadOnlyList<DependencyInfo>>
            {
                [new(DatabaseObjectType.View, "V_TOP")] = [new() { Type = DatabaseObjectType.View, Name = "V_BASE" }],
            },
        };

        var diff = SchemaComparer.Compare(source, target);
        var result = SyncScriptGenerator.Generate(diff);
        var sql = result.Script;

        Assert.True(result.StatementCount > 0);
        // Trigger dropped before table.
        Assert.True(sql.IndexOf("drop trigger \"TRG_LEGACY\"", StringComparison.Ordinal) < sql.IndexOf("drop table \"LEGACY_T\"", StringComparison.Ordinal));
        // Dependent view dropped before base view.
        Assert.True(sql.IndexOf("drop view \"V_TOP\"", StringComparison.Ordinal) < sql.IndexOf("drop view \"V_BASE\"", StringComparison.Ordinal));
        // Stubs emitted before full procedure bodies.
        Assert.True(sql.IndexOf("create procedure \"PROC_A\"", StringComparison.Ordinal) < sql.IndexOf("alter procedure \"PROC_A\"", StringComparison.Ordinal));
        // Package header change triggers RECREATE PACKAGE BODY.
        Assert.Contains("recreate package body \"PKG_1\"", sql, StringComparison.Ordinal);
        // Foreign keys added after CREATE TABLE.
        Assert.True(sql.IndexOf("create table \"CHILD\"", StringComparison.Ordinal) < sql.IndexOf("add constraint \"FK_CHILD_PARENT\"", StringComparison.Ordinal));
        Assert.Contains("SET TERM ^ ;", sql, StringComparison.Ordinal);
        Assert.Contains("SET TERM ; ^", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_PicksAlternateTerminatorWhenBodyContainsCaret()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "source",
            OdsMajor = 13,
            Procedures = new Dictionary<string, ProcedureDefinition>(StringComparer.Ordinal)
            {
                ["PROC_CARET"] = new() { Name = "PROC_CARET", Source = "begin /* a^b */ end", Inputs = [], Outputs = [] },
            },
        };
        var diff = SchemaComparer.Compare(source, new DatabaseSchemaSnapshot { Name = "target", OdsMajor = 13 });
        var result = SyncScriptGenerator.Generate(diff);

        Assert.Contains("SET TERM !! ;", result.Script, StringComparison.Ordinal);
        Assert.Contains("SET TERM ; !!", result.Script, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_OmitsSqlSecurityForFirebird3Target()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "source",
            OdsMajor = 13,
            Procedures = new Dictionary<string, ProcedureDefinition>(StringComparer.Ordinal)
            {
                ["PROC_SEC"] = new() { Name = "PROC_SEC", SqlSecurity = "DEFINER", Source = "begin end", Inputs = [], Outputs = [] },
            },
        };
        var target = new DatabaseSchemaSnapshot { Name = "target", OdsMajor = 12 };
        var diff = SchemaComparer.Compare(source, target);
        var result = SyncScriptGenerator.Generate(diff);

        var ddlLines = result.Script.Split('\n').Where(l => !l.TrimStart().StartsWith("--", StringComparison.Ordinal));
        Assert.DoesNotContain("sql security", string.Join('\n', ddlLines), StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void Generate_RespectsIncludeDropsFalseAndSelectiveInclusion()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "source",
            OdsMajor = 13,
            Generators = new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal)
            {
                ["G_KEEP"] = new() { Name = "G_KEEP", InitialValue = 1, Increment = 1 },
                ["G_SKIP"] = new() { Name = "G_SKIP", InitialValue = 1, Increment = 1 },
            },
        };
        var target = new DatabaseSchemaSnapshot
        {
            Name = "target",
            OdsMajor = 13,
            Generators = new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal)
            {
                ["G_DROP"] = new() { Name = "G_DROP", InitialValue = 1, Increment = 1 },
            },
        };

        var diff = SchemaComparer.Compare(source, target, new SchemaCompareOptions(IncludeDrops: false));
        var onlyKeep = new HashSet<SchemaObjectKey> { new(DatabaseObjectType.Generator, "G_KEEP") };
        var result = SyncScriptGenerator.Generate(diff, onlyKeep);

        Assert.Contains("create sequence \"G_KEEP\"", result.Script, StringComparison.Ordinal);
        Assert.DoesNotContain("G_SKIP", result.Script, StringComparison.Ordinal);
        Assert.DoesNotContain("G_DROP", result.Script, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_DividesTheScriptIntoTitledSections_OnlyForPartsThatHaveStatements()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "source",
            OdsMajor = 13,
            Generators = new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal)
            {
                ["G_NEW"] = new() { Name = "G_NEW", InitialValue = 1, Increment = 1, Description = "Counter" },
            },
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["T_NEW"] = new(new TableDefinition { Name = "T_NEW", Columns = [new() { Name = "ID", DataType = "INTEGER" }] }, []),
            },
            Procedures = new Dictionary<string, ProcedureDefinition>(StringComparer.Ordinal)
            {
                ["P_NEW"] = new() { Name = "P_NEW", Source = "begin end", Inputs = [], Outputs = [] },
            },
        };
        var target = new DatabaseSchemaSnapshot
        {
            Name = "target",
            OdsMajor = 13,
            Generators = new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal)
            {
                ["G_OLD"] = new() { Name = "G_OLD", InitialValue = 1, Increment = 1 },
            },
        };

        var script = SyncScriptGenerator.Generate(SchemaComparer.Compare(source, target)).Script;

        static int Banner(string script, string title) => script.IndexOf("-- " + title + "\r\n", StringComparison.Ordinal) is var crlf and >= 0
            ? crlf : script.IndexOf("-- " + title + "\n", StringComparison.Ordinal);

        var sequences = Banner(script, "Sequences");
        var tables = Banner(script, "Create tables");
        var procedures = Banner(script, "Procedures");
        var descriptions = Banner(script, "Descriptions");
        var drops = Banner(script, "Drop tables, domains, sequences, exceptions and roles");

        // Each banner comes before the statements it introduces, in the order the script has to run them.
        Assert.True(sequences >= 0 && sequences < script.IndexOf("create sequence \"G_NEW\"", StringComparison.Ordinal));
        Assert.True(sequences < tables && tables < script.IndexOf("create table \"T_NEW\"", StringComparison.Ordinal));
        Assert.True(tables < procedures && procedures < script.IndexOf("create or alter procedure \"P_NEW\"", StringComparison.Ordinal));
        Assert.True(procedures < descriptions && descriptions < script.IndexOf("comment on sequence", StringComparison.Ordinal));
        Assert.True(drops < script.IndexOf("drop sequence \"G_OLD\"", StringComparison.Ordinal));

        // Parts with nothing in them get no banner.
        foreach (var unused in new[] { "Drop triggers", "Drop views", "Roles", "Exceptions", "Domains", "Triggers", "Views", "Foreign keys", "Indices" })
            Assert.True(Banner(script, unused) < 0, unused);
    }

    [Fact]
    public void Generate_LeavesOutTheDropSectionsWhenDropsAreOff()
    {
        var target = new DatabaseSchemaSnapshot
        {
            Name = "target",
            OdsMajor = 13,
            Generators = new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal)
            {
                ["G_OLD"] = new() { Name = "G_OLD", InitialValue = 1, Increment = 1 },
            },
        };
        var source = new DatabaseSchemaSnapshot
        {
            Name = "source",
            OdsMajor = 13,
            Generators = new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal)
            {
                ["G_NEW"] = new() { Name = "G_NEW", InitialValue = 1, Increment = 1 },
            },
        };

        var script = SyncScriptGenerator.Generate(SchemaComparer.Compare(source, target, new SchemaCompareOptions(IncludeDrops: false))).Script;

        Assert.DoesNotContain("Drop tables", script, StringComparison.Ordinal);
        Assert.DoesNotContain("G_OLD", script, StringComparison.Ordinal);
    }
}
