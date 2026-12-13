using System.IO;
using System.Net;
using System.Text;
using FireStudio.App.Connections;
using FireStudio.App.Features.DatabaseDocumentation;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.SchemaCompare;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.DatabaseDocumentation;

public sealed class DatabaseDocumentationReportTests
{
    [Fact]
    public void EmptySchemaHasAnAccessibleMessageAndEncodesTheDisplayName()
    {
        var snapshot = new DatabaseSchemaSnapshot { Name = "<svg onload='x'> & 資料", OdsMajor = 13 };
        var details = new DatabaseDetails { OdsMajor = 13, OdsMinor = 1, SqlDialect = 3, ServerVersion = "Firebird 5.0" };
        var html = DatabaseDocumentationReport.Render(snapshot, details, TestContext.Current.CancellationToken);

        Assert.StartsWith("<!doctype html>", html);
        Assert.Contains("<meta charset=\"utf-8\">", html);
        Assert.Contains("<h1>&lt;svg onload=&#39;x&#39;&gt; &amp; 資料</h1>", html);
        Assert.Contains("This database has no user schema objects.", html);
        Assert.Contains("<dd>13.1</dd>", html);
        Assert.Contains("<dd>3</dd>", html);
        Assert.DoesNotContain("<svg", html);
        Assert.DoesNotContain("<nav ", html);
        Assert.Throws<OperationCanceledException>(() => DatabaseDocumentationReport.Render(snapshot, details, new CancellationToken(true)));
    }
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class DatabaseDocumentationDatabaseTests : IDisposable
{
    private const string Parent = "A \"Café\" <&>";
    private const string Description = "Owner's <script>alert('report')</script> & 日本語\nSecond line";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-docs-{Guid.NewGuid():N}");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DatabaseDocumentationDatabaseTests()
    {
        Directory.CreateDirectory(_directory);
        CoreRuntime.Initialize((_, _, _) => { });
    }

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        Directory.Delete(_directory, recursive: true);
    }

    private async Task<IDatabaseSession> OpenAsync(bool legacy)
    {
        var path = Path.Combine(_directory, "private-db-path.fdb");
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        var connector = new FirebirdConnector();
        if (!legacy)
            return await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);

        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
        return await connector.ConnectAsync(settings, Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DocumentsAllObjectGroupsWithCatalogCommentsAndForeignKeyLinks(bool legacy)
    {
        using var session = await OpenAsync(legacy);
        string[] statements =
        [
            "create domain DOC_AMOUNT as integer default 4 not null",
            """create table "A ""Café"" <&>" (PART_A integer not null, PART_B integer not null, primary key (PART_A, PART_B))""",
            """create table Z_CHILD (PART_A integer, PART_B integer, AMOUNT DOC_AMOUNT, NOTE varchar(30), constraint DOC_FK foreign key (PART_A, PART_B) references "A ""Café"" <&>" (PART_A, PART_B))""",
            "comment on table Z_CHILD is " + Ddl.Literal(Description),
            "comment on column Z_CHILD.NOTE is 'Customer note'",
            "create view DOC_VIEW as select PART_A, NOTE from Z_CHILD",
            "create procedure DOC_PROC returns (RESULT integer) as begin RESULT = 1; suspend; end",
            "create function DOC_FUNCTION returns integer as begin return 2; end",
            "create package DOC_PACKAGE as begin function ping returns integer; end",
            "create package body DOC_PACKAGE as begin function ping returns integer as begin return 3; end end",
            "create trigger DOC_TRIGGER for Z_CHILD active before insert as begin new.AMOUNT = 4; end",
            "create sequence DOC_SEQUENCE start with 1 increment by 2",
            "create exception DOC_EXCEPTION 'Invalid amount'",
            "create role DOC_ROLE",
            "create index DOC_INDEX on Z_CHILD (AMOUNT)",
            "insert into Z_CHILD (NOTE) values ('Unpublished row data')",
        ];
        foreach (var statement in statements)
            await session.ExecuteAsync(statement, cancellationToken: Token);

        var html = await DatabaseDocumentationReport.LoadAsync(session, "Example inventory", progress: null, Token);
        var decoded = WebUtility.HtmlDecode(html);
        foreach (var section in new[] { "tables", "views", "procedures", "functions", "packages", "triggers", "domains", "sequences", "exceptions", "roles", "indexes" })
        {
            Assert.Contains($"href=\"#{section}\"", html);
            Assert.Contains($"id=\"{section}\"", html);
        }
        var parentAnchor = "tables-" + Convert.ToHexString(Encoding.UTF8.GetBytes(Parent));
        Assert.Contains($"<a href=\"#{parentAnchor}\"><code>", html);
        Assert.Contains($"id=\"{parentAnchor}\"", html);
        Assert.True(html.IndexOf($"id=\"{parentAnchor}\"", StringComparison.Ordinal) < html.IndexOf(">Z_CHILD</h3>", StringComparison.Ordinal));
        Assert.Contains("""primary key ("PART_A", "PART_B")""", decoded, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("""foreign key ("PART_A", "PART_B")""", decoded, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"#domains-444F435F414D4F554E54\"", html);
        Assert.Contains("<td>No</td><td><code>4</code></td>", html);
        Assert.Contains("Customer note", html);
        Assert.Contains(Description, decoded);
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("Unpublished row data", html);
        Assert.DoesNotContain("private-db-path.fdb", html);
        Assert.DoesNotContain("SYSDBA", html);
        Assert.Contains("create package body \"DOC_PACKAGE\"", decoded, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Invalid amount", decoded);
    }
}
