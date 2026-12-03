# SQL editor results: load more, sort and filter, copy as CSV/TSV/INSERTs

## Context

Next roadmap item (Phase 2, "Query results grid with export", second sub-item): *Load more rows
past the first 1,000, sort and filter results, copy as CSV/TSV/INSERTs*. Today a Run reads at most
1,000 rows (`SqlEditorViewModel.MaxRows`), closes the cursor, commits, and says "first 1,000 rows";
the grid (`SqlEditorView.xaml`, columns built in code from `ValueColumn`) cannot sort
(`CanUserSortColumns="False"`), has no filter, and copies only what WPF's DataGrid gives by default.

Decided with the user:
- **Load more keeps the cursor open** (exact continuation, no re-run), like DBeaver/IBExpert.
- **Sort and filter work on the loaded rows, in the app**, instantly and for any statement; the
  status line says so, and Load all is one click away.

Branch `feature/query-results`. Built bottom up as in `docs/adding-a-feature.md`, TDD, one commit
per layer, no AI co-author trailer (AGENTS.md). Merge after local Debug+Release tests pass.

## Design

### Core — `QueryCursor` (new public type, `connection.h`)

- `std::unique_ptr<QueryCursor> Connection::open_query(sql, parameters, options, stop)`:
  prepares and runs the statement in its own transaction (read committed, as `firebird::Transaction`
  today) and reads the first `options.max_rows` rows. For a SELECT with more rows the cursor and
  its transaction stay open; for anything else (DML, DDL, EXECUTE PROCEDURE) it behaves exactly
  like `execute()` (commits) and the cursor is already finished.
- `QueryCursor`: `const QueryResult& first()` (columns, first batch, `truncated`, `rows_affected`);
  `std::vector<std::vector<Value>> fetch(std::size_t count, const std::atomic<bool>* stop)`;
  `bool finished()`; `void close()` (closes the cursor and **commits** its transaction — a selectable
  procedure may have changed data, and editor statements are committed on success); destructor
  closes too, rolling back if close fails.
- The row read to detect `truncated` is kept as the first row of the next fetch (today it is
  thrown away in `execute_prepared`).
- Every `fetch`/`close` takes the connection mutex and runs inside the existing cancellable window
  (`running`, per-call `stop`), so Stop and the stale-cancel clearing work for fetches too. Reuse:
  `firebird::Transaction`, `Reader`/`read_row`, `describe`, `reading_metadata`, `refine_declared_types`
  (only on `first()`), all in `src/FireStudio.Core/src/firebird/statement.cpp` — split the cursor
  half of `execute_prepared` into a small internal class there rather than duplicating it.
- `Connection::close()` with cursors still open: cursors hold a pointer back to `Connection::Impl`;
  the connection closes/finishes them first (tracked list), so a later `fetch` throws
  `Error(InvalidArgument, "The query was closed.")` instead of touching a freed attachment.
- Tests (`tests/FireStudio.Core.Tests/cursor_tests.cpp`): batches continue exactly (2,500 rows in
  three fetches equal one full read, no row lost or repeated at the 1,000 boundary); non-SELECT is
  finished and committed; close commits; fetch after `Connection::close()` throws; stop flag / cancel
  during fetch → `Error(Cancelled)` and the connection still works; other statements run on the
  same connection while a cursor is open.

### Bridge

- `QueryCursor` ref class (`src/FireStudio.Bridge/QueryCursor.h/.cpp`, added to the vcxproj):
  `property QueryResultData^ First`, `IReadOnlyList<array<Object^>^>^ Fetch(int count, CancellationToken)`,
  `property bool IsFinished`, `Close()`, Dispose/finalizer. Reuses `ToManagedQueryResult` (split out
  a row converter in `QueryResultConversion.cpp`) and the `StopRelay` pattern from
  `DatabaseConnection.cpp` (move it to a shared internal header).
- `DatabaseConnection.OpenQuery(sql, parameters, maxRows, CancellationToken)`.
- Tests in `tests/FireStudio.App.Tests/Connections/EmbeddedDatabaseTests.cs`.

### App — sessions and the editor connection

- `IQueryCursor : IDisposable` (`Connections/IDatabaseSession.cs`): `QueryResultData First`,
  `bool IsFinished`, `Task<IReadOnlyList<object?[]>> FetchAsync(int count, CancellationToken)`.
- `IDatabaseSession.OpenQueryAsync(sql, parameters, maxRows, ct)` in `FirebirdConnector.Session`
  (Task.Run, as today); `FakeSession` gets a scripted fake cursor (rows served in batches, Pending
  support like `ExecuteAsync`, counts of fetches/closes).
- `EditorConnection.OpenQueryAsync(sql, maxRows, ct)` returns an `IQueryCursor` whose `FetchAsync`
  and `Dispose` go through the same gate (one statement or fetch at a time across tabs). The
  editor connection's `Dispose` also closes open cursors (deferred like the session today).
  `ExecuteAsync` stays for other callers.

### App — SQL editor

- `RunAsync` runs each statement with `OpenQueryAsync`. The result shown (last statement with
  rows) keeps its cursor when truncated; every other cursor is closed at once. The kept cursor is
  closed on the next Run, tab close, disconnect, or when it finishes.
- `ResultRows` becomes an `ObservableCollection<object?[]>` that grows.
- **Load more** (next 1,000) and **Load all** buttons under the grid, shown while the cursor is
  open; both go through Stop (Ctrl+Break) like Run, `IsRunning` while fetching. Load more also
  fires when the grid is scrolled to the end (as the table grid's Load more does via its button —
  check `TableDataView.xaml`/`.xaml.cs` and reuse its pattern). Status: "1,000 rows loaded, more
  available" / "4,213 rows". Ruling to note: an open result keeps its read transaction open until closed.
  (Corrected in the final review: besides holding back garbage collection, the open statement
  keeps the tables it reads in use, so a DROP or ALTER of them fails meanwhile. Hence only a
  script's last result stays open, and a SELECT ... WITH LOCK never does.)
- **Sort**: click a header — ascending, descending, off — on a `ListCollectionView` over
  `ResultRows` with a `CustomSort` comparer per `ResultColumnKind` (NULLs first; numbers, `Decimal`
  text parsed as decimal, dates, text ordinal-ignore-case, bytes by length). A new class
  `Features/SqlEditor/ResultComparer.cs`. Turn on `CanUserSortColumns` and handle the
  `Sorting` event in code-behind so the view model owns the sort.
- **Filter**: a "Filter rows" box above the grid; a row matches when any cell's
  `ValueFormatter.Format` text contains the typed text (case-insensitive). Status shows
  "37 of 1,000 loaded rows" and, while more rows exist, "within loaded rows — Load all".
  New rows from Load more are sorted/filtered as they arrive.
- **Copy** (`Features/SqlEditor/ResultExport.cs`, pure functions, unit-tested): `ToTsv`, `ToCsv`
  (RFC 4180 quoting, header row), `ToInserts(tableName, columns, rows)`.
  - Ctrl+C copies the selected cells as TSV with headers (rows in view order).
  - Grid context menu: *Copy as TSV / CSV / INSERT statements* (selected rows, or all visible rows
    when nothing is selected).
  - INSERT literals: NULL; numbers invariant; `Decimal` text as is; strings `'..'` with `''`;
    dates `'2026-12-03'`, times, timestamps; binary as `x'0A1B'`; booleans TRUE/FALSE. Table name:
    the shared `ResultColumn.Relation` when every column comes from one table (quoted with
    `TableQuery.Quote`), otherwise `"TABLE_NAME"` for the user to replace. Column list from
    `Field` when set, else `Name`.
- Strings in `Resources/Strings.resx` (`SqlEditor_` prefix); icons from Lucide via
  `eng/generate-icons.ps1` if needed (`copy`, `filter`, `chevrons-down`).

### Docs

`roadmap.md` (tick the sub-item and "Query results grid with export"), `docs/architecture.md`
(QueryCursor, editor cursors and their transaction), spec + plan into `docs/superpowers/`.

## Critical files

- `src/FireStudio.Core/include/firestudio/core/connection.h`, `src/FireStudio.Core/src/connection.cpp`,
  `src/FireStudio.Core/src/firebird/statement.cpp/.h`
- `src/FireStudio.Bridge/QueryCursor.*` (new), `DatabaseConnection.*`, `QueryResultConversion.*`
- `src/FireStudio.App/Connections/IDatabaseSession.cs`, `FirebirdConnector.cs`, `EditorConnection.cs`
- `src/FireStudio.App/Features/SqlEditor/SqlEditorViewModel.cs`, `SqlEditorView.xaml(.cs)`,
  `ResultComparer.cs`, `ResultExport.cs` (new)
- `tests/FireStudio.App.Tests/Support/Fakes.cs` and the matching test classes

## Verification

1. `eng\build.cmd Debug` and `Release`; `./eng/run-tests.ps1 -Configuration Debug` and `Release` —
   all suites green (core cursor tests, bridge/embedded tests, view-model tests with fakes,
   `ResultExport`/`ResultComparer` unit tests, SQL editor view test in both themes with no binding
   errors).
2. Manual in the app: `select * from rdb$fields a, rdb$fields b` (large) → 1,000 rows, Load more →
   2,000, scroll to end loads more, Load all with Stop; sort a numeric and a text column; filter;
   copy selection, paste into a spreadsheet (TSV) and back into the editor (INSERTs) and run them
   on a copy table.
3. Final whole-branch review by a fresh reviewer, fix pass, then merge `--no-ff`, push, delete the branch.
