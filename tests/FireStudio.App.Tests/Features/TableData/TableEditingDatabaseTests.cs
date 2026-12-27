using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableData;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.TableData;

// Edits a real table through the grid's view model and the embedded engine, so every value kind
// is proven to survive the trip: typed text -> ValueParser -> parameter text -> Firebird.
[Collection(nameof(CoreRuntimeTests))]
public sealed class TableEditingDatabaseTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"firestudio-edit-test-{Guid.NewGuid():N}.fdb");
    private readonly IDatabaseSession _session;
    private readonly FakeDialogService _dialogs = new();
    private readonly TableDataViewModel _table;

    public TableEditingDatabaseTests()
    {
        CoreRuntime.Initialize((_, _, _) => { });
        var settings = new ConnectionSettings { Database = _path, User = "SYSDBA" };
        using (var connection = DatabaseConnection.Create(settings))
        {
            connection.Execute("""
                create table items (
                    id integer not null primary key,
                    name varchar(40),
                    price numeric(10,2),
                    ratio double precision,
                    active boolean,
                    added date,
                    opens time,
                    changed timestamp,
                    note varchar(20) default 'none')
                """, [], 0);
            connection.Execute("insert into items (id, name) values (1, 'Kettle')", [], 0);
            connection.Execute("insert into items (id, name) values (2, 'Toaster')", [], 0);
        }

        _session = new FirebirdConnector().ConnectAsync(settings).GetAwaiter().GetResult();
        _table = new TableDataViewModel(new ActiveConnection(_session, null), "test.fdb", "ITEMS", _dialogs);
    }

    public void Dispose()
    {
        _session.Dispose();
        CoreRuntime.Shutdown();
        File.Delete(_path);
    }

    private void Type(TableRow row, string column, string text)
    {
        var index = _table.Columns.ToList().FindIndex(c => c.Name == column);
        row[index] = ValueParser.Parse(text, _table.Columns[index].Kind);
    }

    private object? Value(TableRow row, string column) =>
        row[_table.Columns.ToList().FindIndex(c => c.Name == column)];

    [Fact]
    public async Task ExportCsv_StreamsCommittedRowsInTheAppliedOrder()
    {
        var token = TestContext.Current.CancellationToken;
        await _session.ExecuteAsync("""
            execute block as
                declare variable n integer = 3;
            begin
                while (n <= 1010) do
                begin
                    insert into items (id, name) values (:n, '');
                    n = n + 1;
                end
            end
            """, cancellationToken: token);
        _table.Filter = "ID >= 2";
        await _table.ApplyFilterCommand.ExecuteAsync(null);
        await _table.SortByCommand.ExecuteAsync("ID");
        await _table.SortByCommand.ExecuteAsync("ID");
        Type(_table.Rows[0], "NAME", "staged edit");
        _table.Filter = "ID = 5";

        var path = Path.ChangeExtension(_path, ".csv");
        try
        {
            _dialogs.FileToSave = path;
            await _table.ExportCsvCommand.ExecuteAsync(null);

            Assert.Null(_table.ErrorMessage);
            Assert.True(_table.HasMoreRows);
            Assert.Equal(1, _table.PendingChanges);
            var lines = await File.ReadAllLinesAsync(path, token);
            Assert.Equal(1010, lines.Length);
            Assert.StartsWith("ID,NAME,PRICE,", lines[0]);
            Assert.StartsWith("1010,\"\",NULL,", lines[1]);
            Assert.StartsWith("2,Toaster,NULL,", lines[^1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ImportCsv_MatchesHeadersAndPreservesQuotedValuesAndDefaults()
    {
        await _table.LoadAsync();
        var path = Path.ChangeExtension(_path, ".csv");
        try
        {
            await File.WriteAllTextAsync(path, "name,ID,ADDED\r\n\"Díaz, \"\"S\"\"\nSur\",3,2026-09-24\r\nNULL,4,NULL\r\n\"\",5,\r\n\"NULL\",6,\r\n",
                TestContext.Current.CancellationToken);
            _dialogs.FileToOpen = path;
            await _table.ImportCsvCommand.ExecuteAsync(null);

            Assert.Null(_table.ErrorMessage);
            Assert.Contains("4", _table.ImportStatus);
            var inserted = _table.Rows.Where(row => (long)row[0]! >= 3).OrderBy(row => row[0]).ToArray();
            Assert.Equal(4, inserted.Length);
            Assert.Equal("Díaz, \"S\"\nSur", Value(inserted[0], "NAME"));
            Assert.Equal(new DateOnly(2026, 9, 24), Value(inserted[0], "ADDED"));
            Assert.Null(Value(inserted[1], "NAME"));
            Assert.Equal("", Value(inserted[2], "NAME"));
            Assert.Equal("NULL", Value(inserted[3], "NAME"));
            Assert.All(inserted, row => Assert.Equal("none", Value(row, "NOTE")));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("ID,NAME\r\n3,Valid\r\n1,Duplicate\r\n")]
    [InlineData("ID,NAME\r\n3,Valid\r\n4,\"Unclosed\r\n")]
    [InlineData("ID,NAME\r\n3,Valid\r\n4,Too,Many\r\n")]
    [InlineData("ID,NAME\r\n3,Valid\r\n999999999999999999999999999,Overflow\r\n")]
    [InlineData("ID,UNKNOWN\r\n3,Invalid\r\n")]
    public async Task ImportCsv_LeavesTheTableUnchangedWhenAnyRecordFails(string csv)
    {
        await _table.LoadAsync();
        var path = Path.ChangeExtension(_path, ".csv");
        try
        {
            await File.WriteAllTextAsync(path, csv, TestContext.Current.CancellationToken);
            _dialogs.FileToOpen = path;
            await _table.ImportCsvCommand.ExecuteAsync(null);

            Assert.NotNull(_table.ErrorMessage);
            Assert.Null(_table.ImportStatus);
            await _table.RefreshCommand.ExecuteAsync(null);
            Assert.Equal(2, _table.Rows.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Commit_WritesEveryValueKind_AndReloadsWhatTheDatabaseHolds()
    {
        await _table.LoadAsync();
        Assert.True(_table.IsEditable);

        var kettle = _table.Rows[0];
        Type(kettle, "PRICE", "19.99");
        Type(kettle, "RATIO", "0.125");
        Type(kettle, "ACTIVE", "true");
        Type(kettle, "ADDED", "2026-09-24");
        Type(kettle, "OPENS", "08:30:15.5");
        Type(kettle, "CHANGED", "2026-09-24 13:45:30.1234");
        _table.DeleteRowsCommand.Execute(new List<TableRow> { _table.Rows[1] });
        var added = _table.AddRow();
        Type(added, "ID", "3");
        Type(added, "NAME", "Blender");

        await _table.CommitCommand.ExecuteAsync(null);

        Assert.Null(_table.ErrorMessage);
        Assert.Equal(0, _table.PendingChanges);
        Assert.Equal(2, _table.Rows.Count);
        kettle = _table.Rows.Single(r => (long)r[0]! == 1);
        Assert.Equal(19.99m, Value(kettle, "PRICE"));
        Assert.Equal(0.125d, Value(kettle, "RATIO"));
        Assert.Equal(true, Value(kettle, "ACTIVE"));
        Assert.Equal(new DateOnly(2026, 9, 24), Value(kettle, "ADDED"));
        Assert.Equal(new TimeOnly(8, 30, 15, 500), Value(kettle, "OPENS"));
        Assert.Equal(new DateTime(2026, 9, 24, 13, 45, 30).AddTicks(1234 * 1000), Value(kettle, "CHANGED"));

        var blender = _table.Rows.Single(r => (long)r[0]! == 3);
        Assert.Equal("Blender", Value(blender, "NAME"));
        Assert.Equal("none", Value(blender, "NOTE")); // Untouched columns get their default.
    }

    [Fact]
    public async Task ValueEditor_SavesBinaryAndLongTextValues()
    {
        await _session.ExecuteAsync("alter table items add photo blob sub_type binary, add notes blob sub_type text",
            cancellationToken: TestContext.Current.CancellationToken);
        await _table.LoadAsync();
        var photo = Enumerable.Range(0, 100_000).Select(i => (byte)i).ToArray();
        var notes = string.Concat(Enumerable.Repeat("A long note. ", 5_000));
        var photoPath = Path.Combine(Path.GetTempPath(), $"firestudio-photo-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(photoPath, photo);
        try
        {
            _dialogs.FileToOpen = photoPath;
            _dialogs.BlobEditor = editor =>
            {
                if (editor.IsBinary)
                    editor.LoadFromFileCommand.Execute(null);
                else
                    editor.Text = notes;
                return true;
            };
            var columns = _table.Columns.Select(c => c.Name).ToList();
            _table.EditValue(_table.Rows[0], columns.IndexOf("PHOTO"));
            _table.EditValue(_table.Rows[0], columns.IndexOf("NOTES"));

            await _table.CommitCommand.ExecuteAsync(null);
        }
        finally
        {
            File.Delete(photoPath);
        }

        Assert.Null(_table.ErrorMessage);
        var kettle = _table.Rows.Single(r => (long)r[0]! == 1);
        Assert.Equal(photo, Value(kettle, "PHOTO"));
        Assert.Equal(notes, Value(kettle, "NOTES"));
    }

    [Fact]
    public async Task FailedCommit_LeavesTheDatabaseUntouched()
    {
        await _table.LoadAsync();
        Type(_table.Rows[0], "NAME", "Changed");
        _table.AddRow(); // No ID: violates NOT NULL, after the update already ran.

        await _table.CommitCommand.ExecuteAsync(null);

        Assert.NotNull(_table.ErrorMessage);
        Assert.Equal(2, _table.PendingChanges);

        var names = await _session.ExecuteAsync("select name from items order by id", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(["Kettle", "Toaster"], names.Rows.Select(r => (string?)r[0]));
    }

    [Fact]
    public async Task Commit_SavesEmptyStringAndNullDistinctly()
    {
        await _table.LoadAsync();
        var nameIndex = _table.Columns.ToList().FindIndex(c => c.Name == "NAME");

        Type(_table.Rows[0], "NAME", string.Empty);
        _table.SetNull(_table.Rows[1], nameIndex);
        await _table.CommitCommand.ExecuteAsync(null);

        Assert.Null(_table.ErrorMessage);
        var row1 = _table.Rows.Single(r => (long)r[0]! == 1);
        var row2 = _table.Rows.Single(r => (long)r[0]! == 2);
        Assert.Equal(string.Empty, row1[nameIndex]);
        Assert.Null(row2[nameIndex]);
    }

    [Fact]
    public async Task Commit_WhenRowDeletedByAnotherConnection_ShowsErrorAndRollsBackAllChanges()
    {
        var token = TestContext.Current.CancellationToken;
        await _table.LoadAsync();

        using var other = await _session.OpenAnotherAsync(token);
        await other.ExecuteAsync("delete from items where id = 1", cancellationToken: token);

        Type(_table.Rows.Single(r => (long)r[0]! == 1), "NAME", "Gone");
        Type(_table.Rows.Single(r => (long)r[0]! == 2), "NAME", "AlsoEdited");

        await _table.CommitCommand.ExecuteAsync(null);

        Assert.Equal(FireStudio.App.Resources.Strings.TableData_RowChangedElsewhere, _table.ErrorMessage);
        Assert.Equal(2, _table.PendingChanges);

        var remaining = await _session.ExecuteAsync("select id, name from items order by id", cancellationToken: token);
        var row = Assert.Single(remaining.Rows);
        Assert.Equal(2L, row[0]);
        Assert.Equal("Toaster", row[1]);
    }

    [Fact]
    public async Task FilterWithTrailingLineComment_StillAppliesRowsClause()
    {
        var token = TestContext.Current.CancellationToken;
        await _session.ExecuteAsync("insert into items (id, name) values (3, 'Lamp')", cancellationToken: token);

        var sql = TableQuery.Build("ITEMS", "ID >= 1 -- note", null, false, skip: 0, take: 1, tieBreak: ["ID"]);
        var result = await _session.ExecuteAsync(sql, maxRows: 1, cancellationToken: token);

        Assert.Single(result.Rows);
        Assert.True(result.Truncated);
        Assert.Equal(1L, result.Rows[0][0]);
    }
}
