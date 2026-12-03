using System.IO;
using FireStudio.App.Features.History;
using FireStudio.App.Features.SqlEditor;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.History;

public sealed class QueryHistoryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"firestudio-history-{Guid.NewGuid():N}");

    public QueryHistoryTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string FilePath => Path.Combine(_folder, "history.jsonl");

    private QueryHistory Open(int maxEntries = QueryHistory.DefaultMaxEntries) =>
        new(FilePath, NullLogger<QueryHistory>.Instance, maxEntries);

    internal static SqlEditorTarget Employee { get; } = new(null, "localhost", 3050, "C:/data/employee.fdb", "SYSDBA", "employee.fdb");

    internal static QueryHistoryEntry Entry(string sql, SqlEditorTarget? target = null, QueryOutcome outcome = QueryOutcome.Rows, long? count = 1) => new()
    {
        At = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero),
        Sql = sql,
        DatabaseName = (target ?? Employee).DatabaseName,
        Target = target ?? Employee,
        DurationMs = 4,
        Outcome = outcome,
        Count = count,
    };

    [Fact]
    public void Add_PutsTheNewestFirst_AndKeepsItAcrossARestart()
    {
        var history = Open();
        history.Add(Entry("select 1"));
        history.Add(Entry("select 2"));

        Assert.Equal(["select 2", "select 1"], history.Entries.Select(entry => entry.Sql));
        Assert.Equal(["select 2", "select 1"], Open().Entries.Select(entry => entry.Sql));
        Assert.Equal(Employee, Open().Entries[0].Target);
    }

    [Fact]
    public void Add_HidesPasswords_InTheListAndTheFile()
    {
        var history = Open();

        history.Add(Entry("create user ann password 'secret'"));

        Assert.Equal("create user ann password '***'", history.Entries[0].Sql);
        Assert.DoesNotContain("secret", File.ReadAllText(FilePath));
    }

    [Fact]
    public void OnlyTheNewestEntriesAreKept_AndTheFileIsCompactedOnStart()
    {
        var history = Open(maxEntries: 3);
        foreach (var i in Enumerable.Range(1, 5))
            history.Add(Entry($"select {i}"));
        Assert.Equal(["select 5", "select 4", "select 3"], history.Entries.Select(entry => entry.Sql));

        var reopened = Open(maxEntries: 3);

        Assert.Equal(["select 5", "select 4", "select 3"], reopened.Entries.Select(entry => entry.Sql));
        Assert.Equal(3, File.ReadAllLines(FilePath).Length);
    }

    [Fact]
    public void ADamagedLine_IsSkipped_AndTheRestLoads()
    {
        var history = Open();
        history.Add(Entry("select 1"));
        File.AppendAllText(FilePath, "{ not json\n");
        Open().Add(Entry("select 2"));

        Assert.Equal(["select 2", "select 1"], Open().Entries.Select(entry => entry.Sql));
    }

    [Fact]
    public void AMissingFolder_IsCreatedOnTheFirstEntry()
    {
        var history = new QueryHistory(Path.Combine(_folder, "new", "history.jsonl"),
            NullLogger<QueryHistory>.Instance);

        history.Add(Entry("select 1"));

        Assert.True(File.Exists(Path.Combine(_folder, "new", "history.jsonl")));
    }

    [Fact]
    public void Summary_SaysWhatHappened()
    {
        Assert.Equal("12 rows · 4 ms", Entry("select", count: 12).Summary);
        Assert.Equal("3 rows affected · 4 ms", Entry("update", outcome: QueryOutcome.Affected, count: 3).Summary);
        Assert.Equal("Executed · 4 ms", Entry("create table", outcome: QueryOutcome.Executed, count: null).Summary);
        Assert.Equal("Cancelled · 4 ms", Entry("select", outcome: QueryOutcome.Cancelled, count: null).Summary);
        Assert.Equal("Failed · 4 ms", (Entry("select", outcome: QueryOutcome.Failed, count: null) with { Error = "boom" }).Summary);
    }

    [Fact]
    public void ThePanel_SearchesTheText_AndCanShowOnlyTheActiveTabsDatabase()
    {
        var history = Open();
        var sales = new SqlEditorTarget(Guid.NewGuid(), "", 3050, "C:/data/sales.fdb", "SYSDBA", "Sales");
        history.Add(Entry("select * from employee"));
        history.Add(Entry("select * from orders", sales));
        history.Add(Entry("update ORDERS set x = 1", sales));
        var panel = new QueryHistoryViewModel(history);

        Assert.Equal(3, panel.Shown.Count);

        panel.SearchText = "orders";
        Assert.Equal(["update ORDERS set x = 1", "select * from orders"], panel.Shown.Select(entry => entry.Sql));

        panel.SearchText = "";
        panel.CurrentTarget = QueryHistoryTests.Employee;
        panel.ThisDatabaseOnly = true;
        Assert.Equal(["select * from employee"], panel.Shown.Select(entry => entry.Sql));

        history.Add(Entry("select 2"));
        Assert.Equal(["select 2", "select * from employee"], panel.Shown.Select(entry => entry.Sql));
    }
}
