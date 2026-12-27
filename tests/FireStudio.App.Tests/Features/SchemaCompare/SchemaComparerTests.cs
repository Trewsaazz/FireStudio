using FireStudio.App.Features.SchemaCompare;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.SchemaCompare;

public sealed class SchemaComparerTests
{
    private static DatabaseSchemaSnapshot Empty(string name = "db", int ods = 13) =>
        new() { Name = name, OdsMajor = ods };

    [Fact]
    public void IdenticalSnapshots_IncludingDifferentIntegConstraintNumbers_HaveNoDiffs()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "source",
            OdsMajor = 13,
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["ORDERS"] = new(new TableDefinition
                {
                    Name = "ORDERS",
                    Description = "Orders",
                    PrimaryKeyName = "INTEG_101",
                    PrimaryKey = ["ID"],
                    Columns =
                    [
                        new() { Name = "ID", DataType = "INTEGER", NotNull = true },
                        new() { Name = "AMOUNT", DataType = "NUMERIC(10,2)", DefaultValue = "0" },
                    ],
                    Checks = [new() { Name = "INTEG_102", Condition = "AMOUNT >= 0" }],
                    UniqueKeys = [new() { Name = "INTEG_103", Columns = ["ID", "AMOUNT"] }],
                    ForeignKeys =
                    [
                        new()
                        {
                            Name = "INTEG_104",
                            Columns = ["ID"],
                            ReferencedTable = "CUSTOMERS",
                            ReferencedColumns = ["ID"],
                            OnUpdate = "NO ACTION",
                            OnDelete = "CASCADE",
                        },
                    ],
                }, []),
            },
        };

        var target = new DatabaseSchemaSnapshot
        {
            Name = "target",
            OdsMajor = 13,
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["ORDERS"] = new(new TableDefinition
                {
                    Name = "ORDERS",
                    Description = "Orders",
                    PrimaryKeyName = "INTEG_901",
                    PrimaryKey = ["ID"],
                    Columns =
                    [
                        new() { Name = "ID", DataType = "INTEGER", NotNull = true },
                        new() { Name = "AMOUNT", DataType = "numeric(10,2)", DefaultValue = "0" },
                    ],
                    Checks = [new() { Name = "INTEG_902", Condition = "AMOUNT >= 0" }],
                    UniqueKeys = [new() { Name = "INTEG_903", Columns = ["ID", "AMOUNT"] }],
                    ForeignKeys =
                    [
                        new()
                        {
                            Name = "INTEG_904",
                            Columns = ["ID"],
                            ReferencedTable = "CUSTOMERS",
                            ReferencedColumns = ["ID"],
                            OnUpdate = "NO ACTION",
                            OnDelete = "CASCADE",
                        },
                    ],
                }, []),
            },
        };

        var diff = SchemaComparer.Compare(source, target);

        Assert.Equal(0, diff.AddedCount);
        Assert.Equal(0, diff.ModifiedCount);
        Assert.Equal(0, diff.RemovedCount);
        Assert.Equal(1, diff.IdenticalCount);
    }

    [Fact]
    public void Generator_IgnoresCurrentValue_DetectsIncrementAndDescription()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "source",
            OdsMajor = 13,
            Generators = new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal)
            {
                ["SEQ_SAME"] = new() { Name = "SEQ_SAME", CurrentValue = 500, Increment = 1, Description = "Same" },
                ["SEQ_INC"] = new() { Name = "SEQ_INC", CurrentValue = 1, Increment = 5, Description = "Updated" },
            },
        };
        var target = new DatabaseSchemaSnapshot
        {
            Name = "target",
            OdsMajor = 13,
            Generators = new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal)
            {
                ["SEQ_SAME"] = new() { Name = "SEQ_SAME", CurrentValue = 42, Increment = 1, Description = "Same" },
                ["SEQ_INC"] = new() { Name = "SEQ_INC", CurrentValue = 999, Increment = 1, Description = "Old" },
            },
        };

        var diff = SchemaComparer.Compare(source, target);

        Assert.Equal(SchemaDiffKind.Identical, diff.Items.Single(i => i.Name == "SEQ_SAME").Kind);
        var modified = diff.Items.Single(i => i.Name == "SEQ_INC");
        Assert.Equal(SchemaDiffKind.Modified, modified.Kind);
        Assert.Equal(2, modified.Details.Count);
    }

    [Fact]
    public void Compare_DetectsAddedModifiedRemoved_AcrossAllObjectTypes()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "source",
            OdsMajor = 13,
            Domains = new Dictionary<string, DomainDefinition>(StringComparer.Ordinal)
            {
                ["D_NEW"] = new() { Name = "D_NEW", DataType = "VARCHAR(20)" },
            },
            Generators = new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal)
            {
                ["G_NEW"] = new() { Name = "G_NEW", InitialValue = 1, Increment = 1 },
            },
            Exceptions = new Dictionary<string, ExceptionDefinition>(StringComparer.Ordinal)
            {
                ["EX_MOD"] = new() { Name = "EX_MOD", Message = "New message" },
            },
            Roles = new Dictionary<string, RoleDefinition>(StringComparer.Ordinal)
            {
                ["R_NEW"] = new("R_NEW", "Reader"),
            },
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["T_NEW"] = new(new TableDefinition { Name = "T_NEW", Columns = [new() { Name = "ID", DataType = "INTEGER" }] }, []),
            },
            Indices = new Dictionary<string, IndexDefinition>(StringComparer.Ordinal)
            {
                ["IX_NEW"] = new() { Name = "IX_NEW", Table = "T_NEW", Columns = ["ID"], Active = true },
            },
            Views = new Dictionary<string, ViewDefinition>(StringComparer.Ordinal)
            {
                ["V_NEW"] = new() { Name = "V_NEW", Source = "select ID from T_NEW", Columns = ["ID"] },
            },
            Functions = new Dictionary<string, FunctionDefinition>(StringComparer.Ordinal)
            {
                ["F_NEW"] = new() { Name = "F_NEW", ReturnType = "INTEGER", Source = "begin return 1; end", Inputs = [] },
            },
            Procedures = new Dictionary<string, ProcedureDefinition>(StringComparer.Ordinal)
            {
                ["P_NEW"] = new() { Name = "P_NEW", Source = "begin end", Inputs = [], Outputs = [] },
            },
            Packages = new Dictionary<string, PackageDefinition>(StringComparer.Ordinal)
            {
                ["PKG_NEW"] = new() { Name = "PKG_NEW", HeaderSource = "begin end", BodySource = "begin end", Routines = [] },
            },
            Triggers = new Dictionary<string, TriggerDefinition>(StringComparer.Ordinal)
            {
                ["TRG_NEW"] = new()
                {
                    Name = "TRG_NEW",
                    Kind = TriggerKind.Database,
                    DatabaseEvent = "CONNECT",
                    Active = true,
                    Source = "begin end",
                },
            },
        };

        var target = new DatabaseSchemaSnapshot
        {
            Name = "target",
            OdsMajor = 13,
            Exceptions = new Dictionary<string, ExceptionDefinition>(StringComparer.Ordinal)
            {
                ["EX_MOD"] = new() { Name = "EX_MOD", Message = "Old message" },
            },
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["T_OLD"] = new(new TableDefinition { Name = "T_OLD", Columns = [new() { Name = "ID", DataType = "INTEGER" }] }, []),
            },
        };

        var diff = SchemaComparer.Compare(source, target);

        Assert.Equal(10, diff.AddedCount);
        Assert.Equal(1, diff.ModifiedCount);
        Assert.Equal(1, diff.RemovedCount);
    }

    [Fact]
    public void Options_IgnoreDescriptionsPositionsAndWhitespace()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "source",
            OdsMajor = 13,
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["T"] = new(new TableDefinition
                {
                    Name = "T",
                    Description = "New desc",
                    Columns =
                    [
                        new() { Name = "B", DataType = "INTEGER" },
                        new() { Name = "A", DataType = "INTEGER" },
                    ],
                }, []),
            },
            Views = new Dictionary<string, ViewDefinition>(StringComparer.Ordinal)
            {
                ["V"] = new() { Name = "V", Columns = ["A"], Source = "select   A\n  from T" },
            },
        };
        var target = new DatabaseSchemaSnapshot
        {
            Name = "target",
            OdsMajor = 13,
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["T"] = new(new TableDefinition
                {
                    Name = "T",
                    Description = "Old desc",
                    Columns =
                    [
                        new() { Name = "A", DataType = "INTEGER" },
                        new() { Name = "B", DataType = "INTEGER" },
                    ],
                }, []),
            },
            Views = new Dictionary<string, ViewDefinition>(StringComparer.Ordinal)
            {
                ["V"] = new() { Name = "V", Columns = ["A"], Source = "select A from T" },
            },
        };

        var strict = SchemaComparer.Compare(source, target);
        Assert.Equal(2, strict.ModifiedCount);

        var relaxed = SchemaComparer.Compare(source, target, new SchemaCompareOptions(
            IgnoreDescriptions: true, IgnoreColumnPositions: true, IgnoreWhitespaceInSource: true));
        Assert.Equal(0, relaxed.ModifiedCount);
        Assert.Equal(2, relaxed.IdenticalCount);
    }

    [Fact]
    public void Compare_EmitsWarningsForCollationKindConversionLegacyUdfAndSqlSecurity()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "source",
            OdsMajor = 13,
            Domains = new Dictionary<string, DomainDefinition>(StringComparer.Ordinal)
            {
                ["D_TXT"] = new() { Name = "D_TXT", DataType = "VARCHAR(10)", Collation = "UNICODE_CI" },
            },
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["T"] = new(new TableDefinition
                {
                    Name = "T",
                    Columns =
                    [
                        new() { Name = "C_COLL", DataType = "VARCHAR(10)", Collation = "UNICODE_CI" },
                        new() { Name = "C_KIND", DataType = "INTEGER", ComputedBy = "1 + 1" },
                    ],
                }, []),
            },
            Functions = new Dictionary<string, FunctionDefinition>(StringComparer.Ordinal)
            {
                ["UDF_OLD"] = new() { Name = "UDF_OLD", Legacy = true, ReturnType = "INTEGER", ModuleName = "m", Entrypoint = "e", Inputs = [] },
            },
            Procedures = new Dictionary<string, ProcedureDefinition>(StringComparer.Ordinal)
            {
                ["P_SEC"] = new() { Name = "P_SEC", SqlSecurity = "DEFINER", Source = "begin end", Inputs = [], Outputs = [] },
            },
        };

        var target = new DatabaseSchemaSnapshot
        {
            Name = "target",
            OdsMajor = 12,
            Domains = new Dictionary<string, DomainDefinition>(StringComparer.Ordinal)
            {
                ["D_TXT"] = new() { Name = "D_TXT", DataType = "VARCHAR(10)", Collation = "UTF8" },
            },
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["T"] = new(new TableDefinition
                {
                    Name = "T",
                    Columns =
                    [
                        new() { Name = "C_COLL", DataType = "VARCHAR(10)", Collation = "UTF8" },
                        new() { Name = "C_KIND", DataType = "INTEGER" },
                    ],
                }, []),
            },
        };

        var diff = SchemaComparer.Compare(source, target);

        Assert.NotEmpty(diff.Items.Single(i => i.Name == "D_TXT").Warnings);
        Assert.Equal(2, diff.Items.Single(i => i.Name == "T").Warnings.Count);
        Assert.NotEmpty(diff.Items.Single(i => i.Name == "UDF_OLD").Warnings);
        Assert.Contains("Firebird 4+", diff.Items.Single(i => i.Name == "P_SEC").Warnings.Single());
    }

    [Fact]
    public void Compare_EmptySnapshots_ReturnsEmptyResult()
    {
        var diff = SchemaComparer.Compare(Empty(), Empty());
        Assert.Empty(diff.Items);
        Assert.Equal(0, diff.AddedCount);
        Assert.Equal(0, diff.ModifiedCount);
        Assert.Equal(0, diff.RemovedCount);
    }

    [Theory]
    [InlineData(13, 12, 10, 5, 5)]
    [InlineData(12, 13, 0, 1, 1)]
    [InlineData(13, 13, 10, 5, 10)]
    [InlineData(12, 12, 0, 1, 0)]
    public void GeneratorCreate_AdjustsStartWithAcrossOdsVersions(
        int sourceOds, int targetOds, long initialValue, long increment, long expectedStart)
    {
        var generator = new GeneratorDefinition
        {
            Name = "SEQ_TEST",
            InitialValue = initialValue,
            Increment = increment,
        };

        var sql = SchemaObjectDdl.GeneratorCreate(generator, sourceOds, targetOds);

        Assert.Equal($"create sequence \"SEQ_TEST\" start with {expectedStart} increment by {increment}", sql);
    }

    [Fact]
    public void SyncScript_AdjustsSequenceStartWithAcrossOdsVersions()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "fb5",
            OdsMajor = 13,
            Generators = new Dictionary<string, GeneratorDefinition>(StringComparer.Ordinal)
            {
                ["SEQ_ORDER"] = new() { Name = "SEQ_ORDER", InitialValue = 1, Increment = 1 },
            },
        };
        var target = new DatabaseSchemaSnapshot { Name = "fb3", OdsMajor = 12 };
        var diff = SchemaComparer.Compare(source, target);

        var sync = SyncScriptGenerator.Generate(diff);

        Assert.Contains("create sequence \"SEQ_ORDER\" start with 0 increment by 1;", sync.Script);
    }

    [Fact]
    public void IndexCreate_EmitsWhereCondition_ForPartialIndex()
    {
        var index = new IndexDefinition
        {
            Name = "UQ_ACTIVE_EMAIL",
            Table = "USERS",
            Columns = ["EMAIL"],
            Unique = true,
            Active = true,
            Condition = "ACTIVE = 1",
        };

        Assert.Equal(
            "create unique index \"UQ_ACTIVE_EMAIL\" on \"USERS\" (\"EMAIL\") where ACTIVE = 1",
            SchemaObjectDdl.IndexCreate(index));
    }

    [Fact]
    public void CompareIndex_ReportsConditionChange_AndSkipsPartialIndexOnOds130()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "fb5",
            OdsMajor = 13,
            OdsMinor = 1,
            Indices = new Dictionary<string, IndexDefinition>(StringComparer.Ordinal)
            {
                ["UQ_EMAIL"] = new()
                {
                    Name = "UQ_EMAIL",
                    Table = "USERS",
                    Columns = ["EMAIL"],
                    Unique = true,
                    Active = true,
                    Condition = "ACTIVE = 1",
                },
            },
        };
        var sameWithoutCondition = new DatabaseSchemaSnapshot
        {
            Name = "fb5-b",
            OdsMajor = 13,
            OdsMinor = 1,
            Indices = new Dictionary<string, IndexDefinition>(StringComparer.Ordinal)
            {
                ["UQ_EMAIL"] = new()
                {
                    Name = "UQ_EMAIL",
                    Table = "USERS",
                    Columns = ["EMAIL"],
                    Unique = true,
                    Active = true,
                },
            },
        };

        var diff = SchemaComparer.Compare(source, sameWithoutCondition);
        var item = Assert.Single(diff.Items);
        Assert.Equal(SchemaDiffKind.Modified, item.Kind);
        Assert.Contains("Condition changed", item.Details);
        Assert.Contains("where ACTIVE = 1", SyncScriptGenerator.Generate(diff).Script);

        var existing = new DatabaseSchemaSnapshot
        {
            Name = "fb3", OdsMajor = 12, Indices = sameWithoutCondition.Indices,
        };
        var skipped = SyncScriptGenerator.Generate(SchemaComparer.Compare(source, existing));
        Assert.Contains("Skipped partial index", skipped.Script);
        Assert.DoesNotContain("drop index", skipped.Script, StringComparison.OrdinalIgnoreCase);

        var fb4Target = new DatabaseSchemaSnapshot { Name = "fb4", OdsMajor = 13, OdsMinor = 0 };
        var fb4Diff = SchemaComparer.Compare(source, fb4Target);
        Assert.NotEmpty(Assert.Single(fb4Diff.Items).Warnings);
        var sync = SyncScriptGenerator.Generate(fb4Diff);
        Assert.DoesNotContain("create unique index", sync.Script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Skipped partial index", sync.Script);
    }

    [Fact]
    public void ColumnDefinitionSql_EmitsIdentityModeAndOptions_AndDowngradesAlwaysOnOds12()
    {
        var always = new ColumnDefinition
        {
            Name = "ID",
            DataType = "BIGINT",
            Identity = true,
            IdentityAlways = true,
        };
        var custom = new ColumnDefinition
        {
            Name = "SEQ",
            DataType = "INTEGER",
            Identity = true,
            IdentityAlways = false,
            IdentityStart = 10,
            IdentityIncrement = 2,
        };

        Assert.Equal("\"ID\" BIGINT generated always as identity", SchemaObjectDdl.ColumnDefinitionSql(always, targetOdsMajor: 13));
        Assert.Equal("\"ID\" BIGINT generated by default as identity", SchemaObjectDdl.ColumnDefinitionSql(always, targetOdsMajor: 12));
        Assert.Equal("\"SEQ\" INTEGER generated by default as identity (start with 10 increment by 2)", SchemaObjectDdl.ColumnDefinitionSql(custom, targetOdsMajor: 13));
        Assert.Equal("\"SEQ\" INTEGER generated by default as identity (start with 9)", SchemaObjectDdl.ColumnDefinitionSql(custom, targetOdsMajor: 12));
    }

    [Fact]
    public void CompareTable_ReportsIdentityModeDifference_AndWarnsOnOds12Downgrade()
    {
        var source = new DatabaseSchemaSnapshot
        {
            Name = "fb5",
            OdsMajor = 13,
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["T"] = new(new TableDefinition
                {
                    Name = "T",
                    Columns = [new() { Name = "ID", DataType = "INTEGER", Identity = true, IdentityAlways = true }],
                }, []),
            },
        };
        var target = new DatabaseSchemaSnapshot
        {
            Name = "fb5-b",
            OdsMajor = 13,
            Tables = new Dictionary<string, TableSchemaEntry>(StringComparer.Ordinal)
            {
                ["T"] = new(new TableDefinition
                {
                    Name = "T",
                    Columns = [new() { Name = "ID", DataType = "INTEGER", Identity = true, IdentityAlways = false }],
                }, []),
            },
        };

        var diff = SchemaComparer.Compare(source, target);
        var item = Assert.Single(diff.Items);
        Assert.Equal(SchemaDiffKind.Modified, item.Kind);
        Assert.Contains(item.Details, d => d.Contains("identity definition"));

        var fb3Diff = SchemaComparer.Compare(source, new DatabaseSchemaSnapshot { Name = "fb3", OdsMajor = 12 });
        Assert.Contains(Assert.Single(fb3Diff.Items).Warnings, w => w.Contains("GENERATED ALWAYS AS IDENTITY"));
    }
}
