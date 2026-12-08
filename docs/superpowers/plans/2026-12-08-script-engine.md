# Script Executive, Milestone 2 (Engine) Implementation Plan

> **For agentic workers:** execute task by task, in order. Each task: failing tests first, build (fails), implement, build and test (passes), commit. Steps use `- [x]` checkboxes. When a step says "measure", run it, write down what happened in this plan file (in the repo copy, see Task 0), and pin it in a test, as Milestone 1 did.

## Context

Next roadmap item: **Script executive → Engine** (`feature/script-engine`), Phase 2. Milestone 1 (`feature/script-core`, merged) gave the layers below the app what scripts need: GDS codes / SQLCODE / SQLSTATE on `CoreException`, `QueryResultData.StatementType`, `ddlInOwnTransaction` (isql's AUTODDL), `IDatabaseConnector.CreateDatabaseAsync`. Nothing in the app uses any of it yet.

This milestone builds the **UI-free script engine** in `src/FireStudio.App/Features/Scripts/` (the design is `docs/superpowers/specs/2026-12-07-script-executive-design.md`, approach 2). It covers:

- isql commands, carried out or noted
- three transaction modes
- the on-error policies: pause, stop, continue, ignore harmless errors
- INPUT, CREATE DATABASE, CONNECT, DROP DATABASE, EXIT and QUIT
- a streaming reader

The SQL editor's existing **Run (Ctrl+Enter / F9) moves onto the engine in this milestone, with no visible change**. This was the user's choice: the existing editor tests then guard the engine before Milestone 3 builds UI on it. **DROP DATABASE is included**, which needs new core, bridge and session work (also the user's choice). Milestone 3 (`feature/script-editor`: Run Script F5, Log and Results tabs, pause banner, gutter, options flyout, Preferences defaults) and Milestone 4 (`feature/script-files`: Run Script File, encoding detection, OUTPUT, benchmark) are **not** part of this plan.

Also in this branch, at the user's request: **the fix for the intermittent app test failure** (`BindingErrors` calling `PresentationTraceSources.Refresh()` on parallel STA threads; WPF's `AvTrace` throws "Nullable object must have a value").

**Outcome:**
- An engine that runs any isql-style script against an `IScriptConnection` through an `IScriptHost`.
- The editor's Run goes through it, and typed isql commands (SET AUTODDL, SET SQL DIALECT 3, SHOW …) are carried out or noted instead of failing in Firebird.
- CONNECT / CREATE DATABASE / DROP DATABASE / INPUT work from Run.
- The app suite is stable.

## Global constraints

- **Branch:** `feature/script-engine` from `main`.
- **Commits:** one commit per task, message `Layer: summary` (layers: Tests, Core, Bridge, App, Engine, Editor, Docs). **No AI co-author trailer and no AI attribution** (AGENTS.md).
- **Build and test:**
  - Build: `cmd /c "eng\build.cmd Debug x64"`. The `dotnet` CLI cannot build the C++ projects. The `'vswhere.exe' is not recognized` line from VsDevCmd is noise.
  - Test: `./eng/run-tests.ps1 -Configuration Debug`.
  - Every task ends with all suites green.
- **Conventions** (`docs/adding-a-feature.md`):
  - Every user-visible string goes in `src/FireStudio.App/Resources/Strings.resx` with the `Script_` prefix (engine) or the existing prefixes.
  - Core errors are `firestudio::core::Error`. A bridge method only converts and wraps with `ToManagedException`. Session methods use `Task.Run(..., ct)` in `FirebirdConnector` and are mirrored in `Support/Fakes.cs`.
  - Tests that use the real engine go in `[Collection(nameof(CoreRuntimeTests))]`. They create their own temp `.fdb` in a field, as `Connections/EmbeddedDatabaseTests.cs:13-24` does, and copy fixtures from `AppContext.BaseDirectory/fixtures/`.
- **No WPF in `Features/Scripts/`:**
  - No `System.Windows*` and no `Theming`. A rule test enforces it (Task 7).
  - `Strings` and `FireStudio.Bridge` types (`CoreException`, `QueryResultData`, `TransactionIsolation`, `ConnectionSettings`) are fine.
- **Threading:** the runner runs on the caller's context and calls the host there, so for the editor that's the UI thread. Never `ConfigureAwait(false)` in `Features/Scripts/`; heavy work happens inside the connection calls, which are already `Task.Run`.
- **Comments:** follow the house style. Every type and non-obvious member gets a one-to-three-line plain-English comment saying what it is for and what it throws.
- **Docs:** update `docs/architecture.md` and `docs/project-layout.md` (AGENTS.md: always).

## Review focus

1. **The editor's Run behaves exactly as before** on every existing test. The only intended differences, each pinned by new tests:
   - isql client commands are carried out or noted;
   - DDL is detected by `StatementType`, so GRANT / REVOKE now also refresh the explorer;
   - CONNECT / CREATE DATABASE / DROP DATABASE / INPUT work.
2. **A split never differs between ScriptReader and `SqlScript.Split`** at any chunk size (Task 5's equivalence test).
3. **Transactions are never silently lost or committed:**
   - Before CONNECT, CREATE DATABASE, DROP DATABASE or the end of the run, an open transaction with work is committed, rolled back or left open only as the options or the user say.
   - Production databases are asked about before any commit.
4. **Harmless means harmless:** only a DROP (or ALTER TABLE … DROP) that failed with `isc_no_meta_update` plus one of the measured not-found codes.
5. **DROP DATABASE:**
   - It cannot happen without the typed name.
   - It is refused on production.
   - It leaves the app consistent (the database is disconnected everywhere, or reconnected if the drop failed).
6. **Memory stays flat:** the reader's buffer is bounded by the longest statement plus one chunk, and the log cap holds.

---

## Task 0: Branch, plan copy, the flaky test

**Files:**
- Create: `docs/superpowers/plans/2026-12-08-script-engine.md` (a copy of this plan; tick its boxes as you go)
- Create: `tests/FireStudio.App.Tests/Support/WpfTracing.cs`
- Modify: `tests/FireStudio.App.Tests/Support/BindingErrors.cs`
- Create: `tests/FireStudio.App.Tests/Support/BindingErrorsTests.cs`

**Cause:**
- `BindingErrors` (`Support/BindingErrors.cs:12-17`) calls `PresentationTraceSources.Refresh()` in its constructor. 26 call sites in 14 view-test classes run on parallel STA threads (`Sta.Run`).
- `Refresh` resets WPF's cached "tracing enabled" flag (`MS.Internal.AvTrace`) while another thread reads it between its null check and `.Value`.
- Seen in a full run: `DialogChromeTests.TitleBar_IsDrawnInThePalette_WithTheDialogsTitleAndAClose(BlobEditor, Champagne)`, at `BindingErrors.cs:14`.

**Fix:** set tracing up once per test process, before any test runs, and never refresh again.

- [x] **Step 1: Branch and plan copy.** Run `git switch -c feature/script-engine` and copy this plan to the repo path above.
- [x] **Step 2: Failing test** in `BindingErrorsTests.cs`:
  - (a) `CatchesABrokenBinding_OnItsOwnThread`: inside `Sta.Run`, create `new BindingErrors()`. Make a `TextBlock` with `DataContext = new object()` and `SetBinding(TextBlock.TextProperty, new Binding("NoSuchProperty"))`, then call `Measure`/`UpdateLayout` (or `GetBindingExpression(...).UpdateTarget()`). Assert that `Messages` has one entry containing `NoSuchProperty`.
  - (b) `ManyThreadsAtOnce_DoNotBreakTracing`: start 8 STA threads that each loop 50 times over (a). Assert no thread threw.

  (b) fails intermittently before the fix; run it a few times to see it.
- [x] **Step 3: Implement.**
  - `WpfTracing.cs`: `internal static class WpfTracing` with `[ModuleInitializer] internal static void Initialize()` calling `PresentationTraceSources.Refresh()` once and setting `PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error`. Comment why: Refresh is not thread-safe against WPF reading the flag on other threads, so it runs once, before any test.
  - If CA2255 fires (`TreatWarningsAsErrors`), suppress it on that method with a justification comment. The test project is an Exe, so it is the module's entry assembly.
  - `BindingErrors` constructor: keep only `PresentationTraceSources.DataBindingSource.Listeners.Add(this)`. Update the class comment to say tracing is enabled once by `WpfTracing`.
- [x] **Step 4: Build and run the app suite 5 times** (`tests/FireStudio.App.Tests/bin/x64/Debug/net10.0-windows/FireStudio.App.Tests.exe`). It must be all green each time.
- [x] **Step 5: Commit** — `Tests: WPF tracing set up once per run, so parallel view tests no longer race in AvTrace`

---

## Task 1: Core — drop a database

**Files:**
- Modify: `src/FireStudio.Core/include/firestudio/core/connection.h` (`Connection::drop`)
- Modify: `src/FireStudio.Core/src/connection.cpp`
- Test: `tests/FireStudio.Core.Tests/script_engine_tests.cpp` (exists since Milestone 1; it already has the Engine13 `TempDatabase` / Engine12 `FixtureCopy("fb3-ods12.fdb")` helper that runs each case on both engines)

**Interface — produces:**
```cpp
// Drops the database this connection is attached to, and detaches. After it returns, is_open()
// is false and the file is gone. Throws Error(Database) when Firebird refuses, e.g. while another
// attachment to the database is open (the connection then stays open and usable), and
// Error(InvalidArgument) if the connection is closed.
void drop();
```

- [x] **Step 1: Read** how `Connection::close()` detaches in `connection.cpp`, i.e. which generation of the OO API call it uses (`detach` or `deprecatedDetach`) and how it releases the attachment and handles the stop flag and mutex. `drop()` must use the matching call (`dropDatabase` or `deprecatedDropDatabase`), so the attachment's lifetime is handled the same way.
- [x] **Step 2: Measure** (print with `MESSAGE` first, on both engines):
  - (a) `drop()` on a fresh database: the file no longer exists and `is_open()` is false.
  - (b) `drop()` while a second `Connection` to the same file is open: record the GDS codes (expected: an "object in use" / lock code), whether this connection is still usable (`execute("select 1 from rdb$database")`), and that the file still exists.
  - (c) `drop()` while this connection has an open `Transaction` (uncommitted insert): record whether Firebird refuses or drops.
  - (d) `drop()` after `close()`: throws `Error(InvalidArgument)`.
- [x] **Step 3: Pin** the measurements as assertions, per engine where they differ. Write them into the repo copy of this plan under "Measured".
- [x] **Step 4: Implement** `drop()`.
- [x] **Step 5: Build and test.**
- [x] **Step 6: Commit** — `Core: drop a database, measured on Engine13 and Engine12`

**Measured (2026-12-08, Firebird 5.0.4 Engine13 and 3.0.14 Engine12, identical):** (a) `drop()` removes the file and detaches. (b) With another attachment open it throws `Error(Database)` with codes 335544510 then `isc_obj_in_use` (335544453); this connection stays open and usable and the file stays. (c) This connection's own open transaction does not block the drop: `drop()` rolls it back first, then drops. (d) After a drop (or close) `drop()` throws `Error(InvalidArgument)`. `close()`'s cleanup of cursors and transactions is shared as `Connection::Impl::end_open_work`.

---

## Task 2: Bridge — drop

**Files:**
- Modify: `src/FireStudio.Bridge/DatabaseConnection.h`, `DatabaseConnection.cpp`
- Test: `tests/FireStudio.App.Tests/Connections/DatabaseConnectionTests.cs` (in `CoreRuntimeTests`)

**Interface — produces:** `void DatabaseConnection::Drop()`, which converts only and throws `CoreException` as the core does.

- [x] **Step 1: Failing tests:**
  - `Create` a temp database, then `Drop()`: the file is gone.
  - A second `DatabaseConnection` open, then `Drop()`: throws `CoreException` with the codes measured in Task 1, and the file still exists.
- [x] **Step 2: Build; fails.**
- [x] **Step 3: Implement.**
- [x] **Step 4: Build and test.**
- [x] **Step 5: Commit** — `Bridge: drop a database`

---

## Task 3: App session — DropDatabaseAsync

**Files:**
- Modify: `src/FireStudio.App/Connections/IDatabaseSession.cs`, `FirebirdConnector.cs`
- Modify: `tests/FireStudio.App.Tests/Support/Fakes.cs` (`FakeSession.DropFailure`, `FakeSession.Dropped`)
- Test: `tests/FireStudio.App.Tests/Connections/EmbeddedDatabaseTests.cs`

**Interface — produces (on `IDatabaseSession`):**
```csharp
// Drops the database this session is attached to and closes the session. Throws CoreException when
// Firebird refuses (e.g. another attachment is open; the session then stays open), and
// OperationCanceledException when cancelled before it started.
Task DropDatabaseAsync(CancellationToken cancellationToken = default);
```

- [x] **Step 1: Failing tests** (real engine):
  - `CreateDatabaseAsync` on a temp path, then `DropDatabaseAsync`: the file is gone.
  - With a second session open from `OpenAnotherAsync`: throws `CoreException`, the file exists, and the first session still runs `select 1 from rdb$database`.
- [x] **Step 2: Build; fails** (the interface member is missing in `FakeSession` too).
- [x] **Step 3: Implement** `FirebirdConnector`'s session through the existing `Task.Run` + `Cancellable` pattern. In `FakeSession`, `DropFailure` (an exception to throw) and `Dropped` (bool).
- [x] **Step 4: Build and test.**
- [x] **Step 5: Commit** — `App: drop a database through the session`

---

## Task 4: Engine — commands and database locations

**Files:**
- Create: `src/FireStudio.App/Features/Scripts/ScriptCommand.cs`, `ScriptCommands.cs`, `DatabaseLocation.cs`
- Modify: `src/FireStudio.App/Features/SqlEditor/SqlChecker.cs` (`IsClientStatement` uses `ScriptCommands`; remove its private `ClientCommands` / `ClientSetCommands` lists)
- Test: `tests/FireStudio.App.Tests/Features/Scripts/ScriptCommandsTests.cs`, `DatabaseLocationTests.cs`; the existing `SqlCheckerTests` must pass unchanged

**Interfaces — produce:**
```csharp
namespace FireStudio.App.Features.Scripts;

// What one statement of a script is: SQL for Firebird, or one of isql's own commands, which the
// runner carries out, notes or refuses itself.
public abstract record ScriptCommand
{
    private ScriptCommand() { }
    public sealed record Sql : ScriptCommand;                                   // sent to Firebird
    public sealed record SetTerm(string Terminator) : ScriptCommand;            // the reader applies it; Classify reports it for completeness
    public sealed record Commit(bool Retain) : ScriptCommand;                   // COMMIT [WORK] [RETAIN]
    public sealed record Rollback(bool Retain) : ScriptCommand;                 // ROLLBACK [WORK] [RETAIN]; not ROLLBACK TO SAVEPOINT (Sql)
    public sealed record SetTransaction(TransactionIsolation Isolation, IReadOnlyList<string> Unsupported) : ScriptCommand;
    public sealed record SetAutoDdl(bool On) : ScriptCommand;                   // SET AUTODDL / SET AUTO [ON|OFF]; bare = ON
    public sealed record SetBail(bool On) : ScriptCommand;                      // SET BAIL [ON|OFF]; bare = ON
    public sealed record SetNames(string Charset) : ScriptCommand;              // SET NAMES cs
    public sealed record SetSqlDialect(int Dialect) : ScriptCommand;            // SET SQL DIALECT n
    public sealed record SetMaxRows(int Rows) : ScriptCommand;                  // SET ROWCOUNT n / SET MAXROWS n; 0 = the options' default
    public sealed record Input(string Path) : ScriptCommand;                    // INPUT 'file' / INPUT file
    public sealed record Output(string? Path) : ScriptCommand;                  // OUTPUT [file]: noted until Run Script File (Milestone 4)
    public sealed record CreateDatabase(DatabaseLocation Location, string? User, string? Password, string? Role,
        int? PageSize, string? Charset /* SET NAMES clause */, string? DefaultCharset, IReadOnlyList<string> Unsupported) : ScriptCommand;
    public sealed record Connect(DatabaseLocation Location, string? User, string? Password, string? Role) : ScriptCommand; // CACHE n accepted and ignored
    public sealed record DropDatabase : ScriptCommand;
    public sealed record Exit : ScriptCommand;                                  // commits, then ends the script
    public sealed record Quit : ScriptCommand;                                  // rolls back, then ends the script
    public sealed record Display(string Command) : ScriptCommand;               // SHOW …, SET LIST/WIDTH/ECHO/…: skipped with a note
    public sealed record Refused(string Command) : ScriptCommand;               // SHELL, EDIT, HELP: never carried out
    public sealed record Malformed(string Command, string Reason) : ScriptCommand; // a client command whose arguments cannot be read
}

public static class ScriptCommands
{
    public static ScriptCommand Classify(string statement);
    // Whether a statement has WITH LOCK outside comments and strings (moved from SqlEditorViewModel.TakesRowLocks).
    public static bool TakesRowLocks(string sql);
    // Whether the statement changes data or schema, as TransactionStatement.Other.ChangesData decides
    // (false for SELECT, WITH, SAVEPOINT, RELEASE, ROLLBACK TO and every client command).
    public static bool ChangesData(string statement);
}

// Where a database is, as a CONNECT or CREATE DATABASE names it. Host "" means local (embedded).
public sealed record DatabaseLocation(string Host, int Port, string Database)
{
    // Throws FormatException with a reason for forms FireStudio cannot use (named pipes, service names).
    public static DatabaseLocation Parse(string spec);
    public bool IsLocal => Host.Length == 0;
    // A relative local path made absolute against baseDirectory; remote and absolute paths unchanged.
    // Returns null when the path is relative and baseDirectory is null.
    public DatabaseLocation? Resolve(string? baseDirectory);
    // The same database (host case-insensitive, port, path compared as full paths for local ones,
    // case-insensitive on Windows).
    public bool SameAs(DatabaseLocation other);
    public static DatabaseLocation Of(ConnectionSettings settings);
}
```

**Classify rules.** Tokenize with `SqlLexer`, skip comments and work on upper-case words (`SqlLexer.Word`); string token values are unquoted with `''` → `'`. Each rule is a test case.

- **No words:** `Sql`.
- **Transaction statements:** COMMIT, ROLLBACK and SET TRANSACTION delegate to `TransactionStatement.Classify` (`Features/SqlEditor/TransactionStatements.cs`) and map its `Commit` / `Rollback` / `SetTransaction` (`Other` → keep classifying). `ROLLBACK TO SAVEPOINT x` → `Sql`.
- **SET commands:**
  - `SET TERM x` → `SetTerm(x)`.
  - `SET AUTODDL` / `SET AUTO` + optional `ON`/`OFF` → `SetAutoDdl`.
  - `SET BAIL` + optional `ON`/`OFF` → `SetBail`.
  - `SET NAMES cs` → `SetNames(cs)`, or `Malformed` without a name.
  - `SET SQL DIALECT n` → `SetSqlDialect(n)`, or `Malformed` without a number.
  - `SET ROWCOUNT n` / `SET MAXROWS n` → `SetMaxRows(n)`, or `Malformed` for a missing or negative number.
- **Display settings** → `Display`: `SET` followed by STATS, LIST, COUNT, ECHO, HEADING, PLAN, PLANONLY, WIDTH, BLOB, BLOBDISPLAY, WARNINGS, WNG, EXEC, PER_TABLE_STATS, KEEP_TRAN_PARAMS, EXPLAIN, or `TIME` when the next word is not `ZONE`. **These lists, together with the SET commands above, must equal today's `SqlChecker.ClientSetCommands`** (`SqlChecker.cs:35`): `TRANSACTION, SQL, NAMES, AUTODDL, AUTO, TERM, STATS, LIST, COUNT, ECHO, HEADING, PLAN, PLANONLY, WIDTH, BLOB, BLOBDISPLAY, ROWCOUNT, WARNINGS, WNG, MAXROWS, EXEC, PER_TABLE_STATS, KEEP_TRAN_PARAMS, BAIL, EXPLAIN`.
- **SET commands that are SQL:** `SET TIME ZONE`, `SET BIND`, `SET DECFLOAT`, `SET ROLE`, `SET TRUSTED ROLE`, `SET SESSION …`, `SET STATEMENT TIMEOUT`, `SET GENERATOR`, `SET STATISTICS INDEX` → `Sql`.
- **`SHOW …`** → `Display`.
- **`INPUT`** + a string or a bare path. The path may be the rest of the statement's text after INPUT, trimmed, for unquoted paths with spaces. → `Input`, or `Malformed` without a path.
- **`OUTPUT`** with or without a path → `Output`.
- **`CREATE DATABASE|SCHEMA 'spec'`** with clauses in any order: `USER u`, `PASSWORD p`, `ROLE r`, `PAGE_SIZE [=] n`, `SET NAMES cs`, `DEFAULT CHARACTER SET cs`. Values are strings or bare words; user and role keep their case when quoted and are upper-cased when bare.
  - Unsupported clauses go, as written, into `Unsupported`: `LENGTH [=] n [PAGE[S]]`, `FILE …` (secondary files), `DIFFERENCE FILE …`, `COLLATION c`.
  - A spec that `DatabaseLocation.Parse` refuses gives `Malformed` with its reason.
- **`CONNECT 'spec'`** with `USER`, `PASSWORD`, `ROLE` and `CACHE n` (ignored) → `Connect`.
- **`DROP DATABASE`** → `DropDatabase`. **`DROP SCHEMA`** alone (isql synonym) → `DropDatabase`.
- **`EXIT` / `QUIT`** → `Exit` / `Quit`.
- **`SHELL`, `EDIT`, `HELP`** (and `?`) → `Refused`.
- **Everything else** → `Sql`.

**`SqlChecker.IsClientStatement(sql)`** becomes `ScriptCommands.Classify(sql) is not ScriptCommand.Sql`. It must keep every existing result, including CREATE/DROP DATABASE/SCHEMA and SET TIME (not ZONE).

**`DatabaseLocation.Parse` rules** (each a test case):
- `inet://host[:port]/path` (also `inet4://`, `inet6://`; `[ipv6]` in brackets) → remote, port 3050 by default.
- `xnet://path` → local.
- `wnet://…` or `\\server\…` → `FormatException("named pipes …")`.
- `^[A-Za-z]:[\\/]` → local drive path. A leading `\`, `/` or `.` → local.
- `host/port:path` → remote, numeric port only. A non-numeric service gives `FormatException`.
- `host:path` → remote, 3050. A single-letter host is a drive (local).
- `[ipv6]:path` / `[ipv6]/port:path`.
- Anything else (no colon) → local path or alias.

- [x] **Step 1: Failing tests:** one `[Theory]` row per rule above, both for `Classify` and for `Parse`.
  - Plus `IsClientStatement` over the same inputs the existing `SqlCheckerTests` use, unchanged.
  - Plus `Resolve`: relative + base dir → absolute; relative + null → null; remote unchanged.
  - Plus `SameAs`: case and `..` segments in local paths.
- [x] **Step 2: Build; fails.**
- [x] **Step 3: Implement.**
- [x] **Step 4: Build and test** (`SqlCheckerTests` unchanged and green).
- [x] **Step 5: Commit** — `Engine: isql commands classified, and database locations as CONNECT names them`

---

## Task 5: Engine — the streaming reader

**Files:**
- Modify: `src/FireStudio.App/Features/SqlEditor/SqlScript.cs` (a chunk-aware split core; the public `Split` overloads keep their exact behaviour)
- Create: `src/FireStudio.App/Features/Scripts/ScriptStatement.cs`, `ScriptReader.cs`
- Test: `tests/FireStudio.App.Tests/Features/Scripts/ScriptReaderTests.cs`; the existing `SqlScriptTests` unchanged

**Interfaces — produce:**
```csharp
// SqlScript: the split core shared by Split and the reader. Splits `text` starting with `terminator`;
// when `final` is false, only statements whose terminator was seen at least one character before the
// end of `text` are returned (a statement cut by the chunk end is left for the next call).
// `consumed`: index just past the last statement or SET TERM taken; `terminatorAfter`: the terminator
// in force at `consumed`.
internal static IReadOnlyList<SqlStatement> SplitChunk(string text, string terminator, bool final,
    out int consumed, out string terminatorAfter);

// One statement read from a script, where it is, and in which file (null for an editor's text).
public sealed record ScriptStatement(string Text, long Start, long Stop, int Line, int Column, string? File);
// Start/Stop: character offsets in the source (plus the source's base offset); Line/Column: 1-based,
// of Start.

// Reads statements from a TextReader a chunk at a time, by SqlScript.Split's rules (SET TERM, PSQL
// bodies, strings and comments), so memory stays flat in the script's size: the buffer holds the
// unread rest of one chunk plus the statement being read.
public sealed class ScriptReader : IDisposable
{
    public const int DefaultChunkSize = 64 * 1024;
    public ScriptReader(TextReader reader, string? file = null, long baseOffset = 0, int baseLine = 1,
        int baseColumn = 1, string terminator = ";", int chunkSize = DefaultChunkSize);
    // The next statement, or null at the end of the text. SET TERM statements are applied, not returned.
    public Task<ScriptStatement?> ReadAsync(CancellationToken cancellationToken);
    public string Terminator { get; }   // in force after the statements read so far
    public long Position { get; }       // characters consumed so far (plus baseOffset)
    public void Dispose();              // disposes the TextReader
}
```

**Implementation notes:**
- Refactor `SqlScript.Split(text, tokens, offset)`'s loop into a private core that also returns, for each statement, whether a terminator ended it, plus where the last terminator was and the terminator in force. `Split` calls it with `final: true`. **Do not change `Split`'s results**: the existing `SqlScriptTests` are the contract.
- The reader keeps a `StringBuilder`/string buffer:
  - It reads `chunkSize` chars with `ReadBlockAsync`, appends them and calls `SplitChunk(buffer, terminator, final: endOfInput)`.
  - It queues the statements, drops `buffer[..consumed]` and keeps the rest.
  - It tracks line and column by counting `\n` (and `\r\n` as one line) in the dropped text and from the buffer start to each statement's `Start`.
- Why `final: false` only takes statements with at least one more character after their terminator in the buffer: the lexer's one-character lookahead (doubled quotes, `--`, `/*`) can only change the token that touches the chunk end.

- [x] **Step 1: Failing tests:**
  - **Equivalence:** for every text in a corpus, and for chunk sizes 1, 2, 3, 7, 64 and 4096, the reader's `(Start, Text)` sequence equals `SqlScript.Split(text)`'s `(Start, Text)`. The corpus is every input string used in `SqlScriptTests` (copy them into a `TheoryData`), plus:
    - SET TERM ^ … ^ SET TERM ;^ around procedures and triggers;
    - EXECUTE BLOCK with nested BEGIN/END and CASE;
    - strings containing `;` and `''`;
    - `q'{…;…}'`;
    - `--` and `/* ; */` comments;
    - a `^^` terminator;
    - CRLF and LF line ends;
    - an unterminated last statement;
    - an unterminated string at the end;
    - an empty text;
    - a text of only comments.
  - **Line and column:** statement 3 of a CRLF text starts at its true line and column, with and without `baseLine`/`baseColumn`.
  - **`Terminator` and `Position`** after each statement.
  - **Memory:** a `TextReader` that generates 200,000 statements of `insert into t values (n);\n` lazily (a custom `TextReader`, never a big string) is read to the end. The test asserts the count and that the reader's internal buffer never exceeded `chunkSize + longest statement`. Expose an `internal int MaxBufferLength` for the test (`InternalsVisibleTo` already exists if `internal` members are tested elsewhere; check the csproj, otherwise add it).
- [x] **Step 2: Build; fails.**
- [x] **Step 3: Implement.**
- [x] **Step 4: Build and test** (SqlScriptTests unchanged and green).
- [x] **Step 5: Commit** — `Engine: a streaming statement reader with SqlScript.Split's rules`

---

## Task 6: Engine — sources and analysis

**Files:**
- Create: `src/FireStudio.App/Features/Scripts/ScriptSource.cs`, `ScriptAnalyzer.cs`
- Test: `tests/FireStudio.App.Tests/Features/Scripts/ScriptAnalyzerTests.cs`

**Interfaces — produce:**
```csharp
// What a run reads: an editor's text (streamed through ScriptReader), statements already split (the
// editor's Run: the statement at the caret, or a selection, split as SqlScript.Split does today),
// or a file (opened through the host, like INPUT).
public abstract record ScriptSource
{
    private ScriptSource() { }
    public sealed record Text(string Value, int Offset = 0, string? BaseDirectory = null) : ScriptSource;
    public sealed record Statements(IReadOnlyList<SqlStatement> Items, string Text, string? BaseDirectory = null) : ScriptSource;
    // Text: the whole editor text the items were split from, for line/column of each item.
    public sealed record File(string Path) : ScriptSource;   // BaseDirectory = the file's folder
}

public sealed record ScriptCounts(int Statements, int Ddl, int Dml, int Queries, int Commands, int ChangingData);
// Ddl: first word CREATE/ALTER/RECREATE/DROP/DECLARE/COMMENT/GRANT/REVOKE, or SET GENERATOR / SET STATISTICS;
// Dml: INSERT/UPDATE/DELETE/MERGE/UPDATE OR INSERT/EXECUTE PROCEDURE/EXECUTE BLOCK; Queries: SELECT/WITH;
// Commands: every non-Sql ScriptCommand; ChangingData: ScriptCommands.ChangesData.

// A DML statement that uses a table or view created or altered earlier in the same transaction:
// Firebird refuses it there (measured in Milestone 1: "Table unknown", 335544580 / -204).
public sealed record DmlOnNewObject(string ObjectName, string? CreatedInFile, int CreatedAtLine, string? UsedInFile, int UsedAtLine);

public sealed record ScriptAnalysis(ScriptCounts Counts, IReadOnlyList<DmlOnNewObject> DmlOnNewObjects);

public static class ScriptAnalyzer
{
    // Reads the whole script once (following INPUT through openInput; a file that cannot be opened,
    // or an INPUT loop, is skipped here: the run reports it). trackNewObjects: as for a run in one
    // transaction without AUTODDL.
    public static Task<ScriptAnalysis> AnalyzeAsync(ScriptSource source, Func<string, CancellationToken, Task<TextReader>> openInput,
        bool trackNewObjects, CancellationToken cancellationToken);
}
```

**New-object tracking** (when `trackNewObjects`):
- Record the name after `CREATE [OR ALTER] | RECREATE | ALTER` `TABLE | VIEW | GLOBAL TEMPORARY TABLE`. Names are normalized: bare → upper case, quoted → as written.
- `COMMIT` clears the set. `SET AUTODDL ON` stops recording and `OFF` resumes. `ROLLBACK` clears the set too.
- A later statement whose first word is INSERT/UPDATE/DELETE/MERGE/SELECT/WITH, and which has an Identifier/QuotedIdentifier token equal to a recorded name, adds one `DmlOnNewObject` per name (first use only).
- Measured in Milestone 1 (b, c): DDL on DDL and EXECUTE PROCEDURE of a new procedure work, so they are not flagged.

- [x] **Step 1: Failing tests:**
  - counts for a mixed script;
  - INPUT followed, with nested counts;
  - an INPUT loop and a missing file skipped;
  - `create table t…; insert into t…` flagged, with lines;
  - quoted `"t"` vs bare `t`;
  - COMMIT in between → not flagged;
  - SET AUTODDL ON in between → not flagged;
  - `create table a; create index … on a` → not flagged;
  - `trackNewObjects: false` → empty.
- [x] **Step 2: Build; fails.**
- [x] **Step 3: Implement.**
- [x] **Step 4: Build and test.**
- [x] **Step 5: Commit** — `Engine: script sources, statement counts and the one-transaction check`

---

## Task 7: Engine — options, log, connection and host contracts

**Files:**
- Create in `src/FireStudio.App/Features/Scripts/`: `ScriptOptions.cs`, `ScriptLogEntry.cs`, `ScriptPosition.cs`, `IScriptConnection.cs`, `IScriptHost.cs`, `SessionScriptConnection.cs`, `HarmlessErrors.cs`
- Create: `tests/FireStudio.App.Tests/Features/Scripts/FakeScriptHost.cs` (test support, scripted answers and recorded calls)
- Test: `tests/FireStudio.App.Tests/Features/Scripts/SessionScriptConnectionTests.cs`, `HarmlessErrorsTests.cs`, `ScriptsRulesTests.cs`

**Interfaces — produce:**
```csharp
public enum ScriptMode { IsqlCompatible, OneTransaction, EachStatement }
public enum ScriptOnError { Pause, Stop, Continue }
public enum ScriptAtEnd { CommitIfNoErrors, Ask, LeaveOpen }

public sealed record ScriptOptions
{
    // IsqlCompatible: one script transaction, DDL committed on its own (AUTODDL ON) unless SET AUTODDL OFF.
    // OneTransaction: one transaction for everything (AUTODDL OFF unless SET AUTODDL ON).
    // EachStatement: every statement commits on its own, unless SET TRANSACTION opened a transaction.
    public ScriptMode Mode { get; init; } = ScriptMode.IsqlCompatible;
    public ScriptOnError OnError { get; init; } = ScriptOnError.Pause;
    public bool IgnoreHarmlessErrors { get; init; } = true;
    public ScriptAtEnd AtEnd { get; init; } = ScriptAtEnd.CommitIfNoErrors;
    public int CommitEvery { get; init; }                           // 0 = off; statements changing data in the script transaction
    public TransactionIsolation Isolation { get; init; } = TransactionIsolation.Snapshot; // isql's default
    public int RowsPerResult { get; init; } = 1000;
    public int MaxResults { get; init; } = 20;                       // the most recent results are kept
    public bool WarnDmlOnNewObjects { get; init; } = true;           // OneTransaction only
    public int LogSuccessLimit { get; init; } = 50_000;              // successes kept; failures/skips always
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(100);
    public const int MaxInputDepth = 32;
}

public enum ScriptEntryStatus { Succeeded, Failed, Ignored, Skipped, Noted, Refused, Declined, Cancelled }
// Ignored: a harmless error; Skipped: failed and skipped by the user (counts as an error);
// Noted: a client command not carried out (display settings, SHOW, OUTPUT, COMMIT with nothing open);
// Declined: the user said no to a question the statement asked (production commit, CONNECT …).
public enum ScriptEntryOutcome { None, Rows, Affected, Executed, Committed, RolledBack, TransactionStarted, NothingToEnd, Command }

public sealed record ScriptLogEntry(
    int Ordinal,                      // 1-based over the whole run (INPUT files included)
    ScriptStatement? Statement,       // null for the runner's own commits (CommitEvery)
    ScriptCommand? Command,
    ScriptEntryStatus Status,
    ScriptEntryOutcome Outcome,
    long? Count,                      // rows read or affected
    ResultStatementType? StatementType,
    TimeSpan Elapsed,
    string? Message,                  // Firebird's message, or the engine's note / reason
    CoreException? Error,             // null for failures the engine decided (refusals, unsupported options, IO)
    long? ErrorOffset);               // absolute offset of Firebird's "line x, column y" in the source

public sealed record ScriptResultSet(int Ordinal, ScriptStatement Statement, QueryResultData Data);
public sealed record ScriptProgress(int Done, int Failed, int? Total, TimeSpan Elapsed, string? File, int Line);

// Where to start again: one frame per source, outermost first (the top source, then each INPUT file
// open at that point). Each frame is the start of the statement to run next in that source.
public sealed record ScriptFrame(string? File, long Offset, int Line, int Column, string Terminator);
public sealed record ScriptPosition(IReadOnlyList<ScriptFrame> Frames);

// One database a script runs on, and the script transaction on it (at most one). The runner owns no
// Firebird objects: the editor keeps its tab's transaction behind this interface; a file run (and the
// tests) use SessionScriptConnection.
public interface IScriptConnection
{
    string DatabaseName { get; }
    bool IsProduction { get; }
    ConnectionSettings Settings { get; }        // CONNECT's defaults (server, user, charset)
    bool InTransaction { get; }
    TransactionIsolation? TransactionIsolation { get; }
    // Runs one statement in its own transaction, committed when the cursor is disposed.
    Task<IQueryCursor> RunAsync(string sql, int maxRows, CancellationToken cancellationToken);
    Task BeginAsync(TransactionIsolation isolation, CancellationToken cancellationToken);
    // Runs one statement in the open transaction (see IDatabaseTransaction.OpenQueryAsync for ddlInOwnTransaction).
    Task<IQueryCursor> RunInTransactionAsync(string sql, int maxRows, bool ddlInOwnTransaction, CancellationToken cancellationToken);
    // Commit / rollback the open transaction; retain: begin a new one with the same isolation.
    // Commit throws CoreException with the transaction still open; rollback always ends it.
    Task CommitAsync(bool retain, CancellationToken cancellationToken);
    Task RollbackAsync(bool retain, CancellationToken cancellationToken);
}

public abstract record ErrorDecision
{
    private ErrorDecision() { }
    public sealed record Retry(string Text) : ErrorDecision;   // run this text in the failed statement's place
    public sealed record Skip : ErrorDecision;
    public sealed record SkipAll : ErrorDecision;             // continue, skipping later failures without asking
    public sealed record Stop : ErrorDecision;
}
public enum EndChoice { Commit, Rollback, LeaveOpen }
public enum OneTransactionChoice { RunAnyway, UseIsqlCompatible, Cancel }
public sealed record ScriptConnectRequest(DatabaseLocation Location, string? User, string? Password, string? Role, string Charset, IScriptConnection? Current);
public sealed record ScriptCreateRequest(DatabaseLocation Location, string? User, string? Password, string? Role, int PageSize, string? DefaultCharset, string Charset, IScriptConnection? Current);

// What the runner needs from whoever shows it: questions, databases, files, and reports. Called on
// the context RunAsync was called from. Question methods may throw OperationCanceledException (the
// run is stopped).
public interface IScriptHost
{
    Task<bool> ConfirmProductionRunAsync(IScriptConnection connection, ScriptAnalysis analysis, CancellationToken ct);
    Task<bool> ConfirmProductionCommitAsync(IScriptConnection connection, CancellationToken ct);
    Task<OneTransactionChoice> ConfirmOneTransactionAsync(IReadOnlyList<DmlOnNewObject> risks, CancellationToken ct);
    Task<ErrorDecision> DecideOnErrorAsync(ScriptLogEntry failure, CancellationToken ct);
    // allowLeaveOpen false before CONNECT / CREATE / DROP DATABASE: the transaction cannot stay behind.
    Task<EndChoice?> ChooseAtEndAsync(IScriptConnection connection, int failures, bool allowLeaveOpen, CancellationToken ct);
    Task<IScriptConnection?> ConnectAsync(ScriptConnectRequest request, CancellationToken ct);        // null: declined
    Task<IScriptConnection?> CreateDatabaseAsync(ScriptCreateRequest request, CancellationToken ct);  // null: declined
    Task<bool> DropDatabaseAsync(IScriptConnection connection, CancellationToken ct);                 // false: declined
    Task<TextReader> OpenInputAsync(string fullPath, CancellationToken ct);                           // throws IOException
    void OnStatement(ScriptLogEntry entry);
    void OnResult(ScriptResultSet result);
    void OnProgress(ScriptProgress progress);
}

public static class HarmlessErrors
{
    // Firebird's codes for DROP of a missing object, measured in Milestone 1 (both engines): the status
    // starts with isc_no_meta_update (335544351) and ends with one of these.
    public static IReadOnlySet<long> NotFoundCodes { get; }  // 336397206 table, 336397207 view, 336068748 procedure,
        // 336068649 function, 336068755 trigger, 336068656 index, 335544463 generator/sequence,
        // 336068752 exception, 336068697 domain, 336068864 package, 336068763 role,
        // 336068784 ALTER TABLE … DROP column, 336068738 DROP CONSTRAINT
    // A DROP (or ALTER TABLE … DROP …) whose error is "not found": 336397206 also ends
    // "ALTER TABLE no_such ADD …", so the statement must be a drop as well.
    public static bool IsHarmless(string statement, CoreException error);
}
```

**`SessionScriptConnection(IDatabaseSession session, string databaseName, bool isProduction, bool ownsSession) : IScriptConnection, IDisposable`:**
- `RunAsync` → `session.OpenQueryAsync(sql, maxRows: maxRows, cancellationToken: ct)`.
- `BeginAsync` → `session.BeginTransactionAsync(isolation, ct)`.
- `RunInTransactionAsync` → `transaction.OpenQueryAsync(sql, maxRows, ddl, ct)`.
- Commit/rollback with retain as described.
- Tracks DDL that ran inside the transaction (`StatementType == Ddl` with `ddlInOwnTransaction == false`). When such a transaction commits it raises `event EventHandler? SchemaChanged`, which is how a file run's host learns of it.
- `Dispose` rolls back an open transaction and disposes the session if owned.

**`ScriptsRulesTests.Engine_DoesNotUseWpf`:** read every `.cs` under `src/FireStudio.App/Features/Scripts/`, locating the source tree the way `ThemeRulesTests` locates XAML (read it and reuse its helper). Assert that none contains `System.Windows` or `FireStudio.App.Theming`.

- [x] **Step 1: Failing tests:**
  - `HarmlessErrors`: each code with `drop table x`; `alter table x drop c`; `alter table no_such add c int` with 336397206 → not harmless; a DROP with an unrelated code → not harmless; a `CoreException` without codes → not harmless. Build exceptions with the bridge's `CoreException(message, kind, long[] gdsCodes, sqlCode, sqlState)`.
  - `SessionScriptConnection` over `FakeSession` / `FakeTransaction`: the flag passes through, retain begins again with the same isolation, commit failure keeps it open, Dispose rolls back.
  - The WPF rule test.
- [x] **Step 2: Build; fails.**
- [x] **Step 3: Implement.**
- [x] **Step 4: Build and test.**
- [x] **Step 5: Commit** — `Engine: options, log entries, the connection and host contracts, harmless errors`

---

## Task 8: Engine — the runner: statements, transactions, errors

**Files:**
- Create: `src/FireStudio.App/Features/Scripts/ScriptRunner.cs`, `ScriptRunOutcome.cs`
- Modify: `src/FireStudio.App/Resources/Strings.resx` (`Script_*` messages)
- Test: `tests/FireStudio.App.Tests/Features/Scripts/ScriptRunnerTests.cs` (fakes: `SessionScriptConnection` over `FakeSession`, `FakeScriptHost`, `ManualTime` from `Fakes.cs` for progress)

**Interfaces — produce:**
```csharp
public enum ScriptRunState { Idle, Running, Paused, Finished }
public enum ScriptRunEnd { Completed, Stopped /* by an error or a Stop decision */, Cancelled, Declined /* never started */, Exited }
public enum ScriptEndAction { None, Committed, RolledBack, LeftOpen }

public sealed record ScriptRunOutcome(
    ScriptRunEnd End,
    int Completed,                  // Succeeded + Noted + Ignored entries (the editor's "done")
    int Failed,                     // Failed + Skipped
    int Total,                      // entries logged
    ScriptLogEntry? FirstFailure,
    ScriptLogEntry? LastEntry,
    QueryResultData? LastRows,      // the last result with columns
    IQueryCursor? OpenCursor,       // that result's query when the LAST statement produced it and it may stay open; the caller owns it
    ScriptPosition? ContinueAt,     // the failed or cancelled statement, for Continue
    IScriptConnection? Connection,  // where the script ended (after CONNECT …); null after DROP DATABASE
    ScriptEndAction EndAction,
    bool DdlCommittedOnItsOwn,      // DDL committed by EachStatement or AUTODDL: the schema changed
    int SuccessesNotKept,
    TimeSpan Elapsed);

// Runs one script once (Continue makes a new runner with startAt). Not thread-safe: one caller.
public sealed class ScriptRunner
{
    public ScriptRunner(IScriptHost host, ScriptOptions options, TimeProvider? time = null);
    public ScriptRunState State { get; }
    public event EventHandler? StateChanged;
    public IReadOnlyList<ScriptLogEntry> Log { get; }          // capped as ScriptOptions says
    public IReadOnlyList<ScriptResultSet> Results { get; }     // the most recent MaxResults
    // Throws InvalidOperationException when called twice. Never throws CoreException: failures are entries.
    public Task<ScriptRunOutcome> RunAsync(IScriptConnection? connection, ScriptSource source, ScriptPosition? startAt, CancellationToken cancellationToken);
}
```

**The run, in order** (each bullet is at least one test):

1. **Before the run:**
   - Analyze (`ScriptAnalyzer`) when the source is `Text` or `Statements` (cheap), or when `connection.IsProduction`, or when `Mode == OneTransaction && WarnDmlOnNewObjects`. A `File` source is analyzed only for those last two.
   - If `connection?.IsProduction` → `ConfirmProductionRunAsync`. Declined → `End = Declined`, nothing runs.
   - Then, if `OneTransaction && WarnDmlOnNewObjects && risks.Count > 0` → `ConfirmOneTransactionAsync`: `UseIsqlCompatible` switches the mode for this run, `Cancel` → `Declined`.
   - `Total` for progress = `analysis.Counts.Statements` when analyzed.
2. **Reading:**
   - A stack of `ScriptReader`s (top source, then INPUT files). `Statements` sources are iterated directly. Line/column come from the item's `Start` in `Text`.
   - `startAt` opens each frame's source and skips to its `Offset` (for text, substring; for files, read and discard `Offset` chars), with the frame's terminator, line and column.
3. **Where a statement runs:**
   - In the open script transaction if `connection.InTransaction`.
   - Otherwise by mode: `EachStatement` → `RunAsync`; `IsqlCompatible` / `OneTransaction` → `BeginAsync(options.Isolation)` first.
   - `ddlInOwnTransaction` = the AUTODDL state: on for IsqlCompatible and off for OneTransaction at start, changed by `SET AUTODDL`.
   - Rows kept = `SET MAXROWS` value or `RowsPerResult`.
4. **Cursors:**
   - Before each statement, dispose the previous statement's cursor (an open query keeps its tables in use; today's rule, `SqlEditorViewModel.cs:454-457`).
   - A result with columns → `OnResult`, added to `Results`, remembered as `LastRows`.
   - The last statement's cursor survives into `OpenCursor` when it is not finished and (it ran in a transaction, or `!ScriptCommands.TakesRowLocks(text)`). Otherwise it is disposed.
5. **Entries:**
   - Outcome is `Rows` (count = rows read) when there are columns, else `Affected` when `RowsAffected` has a value, else `Executed`, with `StatementType` from the result.
   - `OnStatement` is called after `OnResult`.
   - Log cap: keep every non-`Succeeded`, keep the first `LogSuccessLimit` successes, count the rest.
6. **Errors** (`CoreException`):
   - Build the entry with `Error`, `Message = ex.Message` and `ErrorOffset` = `statement.Start + SqlScript.OffsetOf(statement.Text, line, column)` when `SqlScript.ErrorPosition(ex.Message)` finds one.
   - If `IgnoreHarmlessErrors && HarmlessErrors.IsHarmless(text, ex)` → `Ignored`, continue.
   - Else by policy (current, after SET BAIL):
     - `Stop` → `Failed`, `End = Stopped`.
     - `Continue` → `Failed`, go on.
     - `Pause` (unless SkipAll was chosen) → `State = Paused`, then `DecideOnErrorAsync`:
       - `Retry(text)` runs the new text in its place as a new entry (and may pause again);
       - `Skip` → `Skipped`;
       - `SkipAll` → `Skipped`, and later failures are `Skipped` without asking;
       - `Stop` → `Stopped`.
   - A failed statement inside a transaction leaves it usable (Firebird's statement savepoint; already pinned in Milestone 1).
   - `ContinueAt` = the failed statement's frames.
7. **Cancellation:**
   - `OperationCanceledException` from any connection call or question → a `Cancelled` entry for the running statement, `End = Cancelled`, and `ContinueAt` at it.
   - The token is also checked between statements.
8. **Transaction commands:**
   - `Commit(retain)` / `Rollback(retain)`:
     - With no open transaction → `Noted` / `NothingToEnd`, no time (today's `SqlEditor_AutoCommitNothingToEnd`).
     - On production, commit first calls `ConfirmProductionCommitAsync`; declined → `Declined` entry, `End = Cancelled` (today: a declined typed COMMIT ends the run as cancelled).
     - Commit failure → `Failed` with `Error`, transaction still open, policy applies.
   - `SetTransaction`:
     - With `Unsupported` → `Failed`, message `Script_SetTransactionUnsupported`, the same text as `SqlEditor_SetTransactionUnsupported`.
     - With a transaction already open → `Failed`, `Script_TransactionAlreadyOpen`, the same text as today's.
     - Otherwise `BeginAsync(isolation)` → `Succeeded` / `TransactionStarted`.
9. **Commit every N:**
   - Count statements run in the script transaction with `ScriptCommands.ChangesData`. At N → commit (production: ask once per run, and a decline turns CommitEvery off for the run).
   - Log an entry with `Statement = null`, `Outcome = Committed` and the message `Script_CommittedAfter` ("Committed after {0} statements").
10. **At the end** (completed, stopped, cancelled or exited), if `connection.InTransaction`:
    - **The transaction was open before the run and the run did nothing in it:** leave it.
    - **The runner began it and nothing ran in it:** roll it back silently.
    - **Otherwise:**
      - `LeaveOpen` → leave.
      - `CommitIfNoErrors` with `Failed == 0` and `End == Completed` → commit (production: ask; declined → ask the end choice).
      - Otherwise `ChooseAtEndAsync(allowLeaveOpen: true)`; null → leave open.
    - Set `EndAction`.
11. **Progress:** `OnProgress` at most once per `ProgressInterval` (from `TimeProvider`), plus once at the end.
12. **State:** `Running` → `Paused` while waiting for a decision → `Finished`, with `StateChanged` on each change.

- [x] **Step 1: Failing tests** for every numbered rule above against fakes. Name them after the rule, e.g. `IsqlCompatible_RunsDdlWithItsOwnCommit_AndTheRestInOneTransaction`, `EachStatement_CommitsEveryStatement`, `Pause_RetryWithNewText_RunsItInPlace`, `SkipAll_DoesNotAskAgain`, `HarmlessDrop_IsIgnored_AndCountsAsDone`, `OneTransaction_WarnsAboutDmlOnNewTables_AndCanSwitchMode`, `Production_AsksOnceBeforeTheRun`, `Production_DeclinedCommit_CancelsTheRun`, `CommitEvery_CommitsAfterN_ChangingStatements`, `AtEnd_CommitIfNoErrors_AsksAfterAFailure`, `OnlyTheLastStatementsCursor_StaysOpen`, `WithLock_InItsOwnTransaction_IsNotKeptOpen`, `LogCap_KeepsFailures_AndCountsExtraSuccesses`, `Progress_IsThrottled`, `ContinueAt_PointsAtTheFailedStatement`, `StartAt_ResumesThere_WithItsTerminator`.
- [x] **Step 2: Build; fails.**
- [x] **Step 3: Implement.** Keep `RunAsync` readable: a loop over `NextStatementAsync()`, with `ExecuteSqlAsync`, `ExecuteCommandAsync` (Task 9 fills most of its cases), `HandleFailureAsync` and `EndAsync` as private methods.
- [x] **Step 4: Build and test.**
- [x] **Step 5: Commit** — `Engine: the script runner — modes, transactions, error policies, results and progress`

---

## Task 9: Engine — the runner: isql commands, INPUT, databases

**Files:**
- Modify: `src/FireStudio.App/Features/Scripts/ScriptRunner.cs`, `Strings.resx`
- Test: `tests/FireStudio.App.Tests/Features/Scripts/ScriptRunnerCommandsTests.cs`

**Rules** (each a test):
- **SET commands:**
  - `SetAutoDdl` → AUTODDL state. In `EachStatement` it is `Noted` (no effect), otherwise `Succeeded` / `Command`.
  - `SetBail(on)` → policy `Stop` / `Continue` for the rest of the run → `Succeeded`.
  - `SetNames(cs)` → the charset for later CONNECT / CREATE.
  - `SetSqlDialect(3)` → `Noted`. Any other dialect → `Failed`, `Script_DialectNotSupported` (dialects 1 and 2 are non-goals).
  - `SetMaxRows(n)` → rows per result (0 = `RowsPerResult`).
- **Notes and refusals:**
  - `Display` → `Noted`, `Script_DisplayCommandSkipped` ("{0}: an isql display command; skipped").
  - `Output` → `Noted`, `Script_OutputNotYet` ("OUTPUT comes with Run Script File; skipped").
  - `Refused` → `Refused`, `Script_CommandRefused`.
  - `Malformed` → `Failed`, message = its reason.
  - None of these are errors except `Malformed` and the unsupported dialect.
- **`Input(path)`:**
  - Resolve against the current source's base directory: the including file's folder, or `ScriptSource.Text.BaseDirectory` / `Statements.BaseDirectory`. Relative with no base → `Failed`, `Script_InputNeedsFullPath`.
  - Refuse loops (full paths compared case-insensitively along the stack) with `Script_InputLoop` ("a.sql → b.sql → a.sql"), and depth over `MaxInputDepth`.
  - `OpenInputAsync` throws `IOException` → `Failed` (message), then policy.
  - Otherwise push a reader (`file` = full path), log `Succeeded` / `Command` for the INPUT line, and pop at its end. The terminator and AUTODDL carry into and out of the file as in isql.
- **`Connect` / `CreateDatabase`:**
  - Resolve the location; relative with no base → `Failed`. `CreateDatabase.Unsupported` → `Failed` (`Script_CreateDatabaseUnsupported`, listing them).
  - If the current connection has an open transaction with work, call `ChooseAtEndAsync(allowLeaveOpen: false)`. Null → `Declined`, `End = Cancelled`.
  - Then call `host.ConnectAsync` / `CreateDatabaseAsync` with charset = SET NAMES ?? the current connection's ?? "UTF8", and page size = clause ?? 16384 (the app's default, `CreateOptions`). Null → `Declined`, `End = Cancelled`.
  - On success: switch `connection`, reset per-connection state (AUTODDL to the mode's default; MAXROWS stays), and log `Succeeded`.
  - If the new connection `IsProduction` and the old one was not → `ConfirmProductionRunAsync` (with the analysis of what is left, or the whole analysis), declined → `Cancelled`.
  - `CoreException` → `Failed` (with `Error`).
- **`DropDatabase`:**
  - No connection → `Failed`, `Script_NoDatabase`.
  - Production → `Refused`, `Script_DropRefusedOnProduction`.
  - Otherwise end any transaction as for CONNECT, then `host.DropDatabaseAsync`. False → `Declined`, `End = Cancelled`.
  - True → `Succeeded`, `connection = null`.
  - `CoreException` → `Failed`.
- **No connection:** any SQL statement → `Failed`, `Script_NoDatabase` ("No database: CONNECT or CREATE DATABASE first"), then policy.
- **`Exit`:** commit an open transaction (production: ask; declined → `Declined` / `Cancelled`), then `End = Exited`, nothing more read. **`Quit`:** roll back, then `Exited`.

- [x] **Step 1: Failing tests** for each rule. INPUT uses `FakeScriptHost.Files` (a dictionary path → text). CONNECT, CREATE and DROP use `FakeScriptHost` returning a second `SessionScriptConnection` over another `FakeSession`.
- [x] **Step 2: Build; fails.**
- [x] **Step 3: Implement.**
- [x] **Step 4: Build and test.**
- [x] **Step 5: Commit** — `Engine: isql commands, INPUT, CONNECT, CREATE DATABASE and DROP DATABASE in the runner`

---

## Task 10: Engine — end to end on the real engines

**Files:**
- Test: `tests/FireStudio.App.Tests/Features/Scripts/ScriptRunnerDatabaseTests.cs` (`[Collection(nameof(CoreRuntimeTests))]`; temp databases as `EmbeddedDatabaseTests` does; a real `FirebirdConnector`, `SessionScriptConnection`, and a host that answers from fields and opens real files from a temp folder)

- [x] **Step 1: Tests** (Engine13 on a new database; the cases marked ✱ also on a copy of `fixtures/fb3-ods12.fdb` for Engine12):
  - ✱ IsqlCompatible: `create table t; insert into t values (1); select * from t;` all succeed; after the run (CommitIfNoErrors) a second session sees the row.
  - ✱ OneTransaction with the warning answered `RunAnyway`: the insert fails with GDS 335544580 (measured in Milestone 1). Answered `UseIsqlCompatible`: everything succeeds.
  - ✱ `drop table no_such; drop view no_such; drop procedure no_such; drop generator no_such;` with IgnoreHarmlessErrors → all `Ignored`, `Failed == 0`. Without it → 4 failures with OnError Continue.
  - Pause: a duplicate-key insert pauses, `Retry` with a corrected statement succeeds, and the transaction's earlier work is still there.
  - `create database '<temp>/b.fdb' user 'SYSDBA' page_size 8192 default character set WIN1252;` then `create table x (id int); insert …; commit;`. The host creates through `CreateDatabaseAsync`. Afterwards `b.fdb` has the table, page size 8192 and charset WIN1252.
  - `connect '<temp>/a.fdb' user 'SYSDBA';` switches: a following insert lands in `a.fdb`.
  - `drop database;` on a database with no other attachment: the file is gone, and a following statement fails with `Script_NoDatabase`.
  - INPUT: a main script INPUTs `sub/one.sql`, which INPUTs `two.sql` relative to `sub/`. All statements run, and the log entries carry each file and line.
  - SET TERM inside an INPUT file around a procedure; the procedure works.
  - COMMIT RETAIN and ROLLBACK typed in the script behave as in isql.
- [x] **Step 2: Build and run;** fix the engine where reality differs from the fakes (note anything surprising in the plan's "Measured").
- [x] **Step 3: Commit** — `Engine: end-to-end script runs on Engine13 and Engine12`

**Measured (2026-12-08, Firebird 5.0.4 Engine13 and 3.0.14 Engine12):** In `IsqlCompatible` mode (AUTODDL ON, Snapshot isolation), starting the script's Snapshot transaction before running an auto-committed DDL statement makes that Snapshot transaction unable to see the newly committed object when later DML runs in it. `ScriptRunner` now runs `ScriptCommands.IsAutoDdlStatement` statements via `RunAsync` (their own transaction) whenever no script transaction is open yet.

---

## Task 11: App — databases for scripts, and the typed confirmation

**Files:**
- Create: `src/FireStudio.App/Connections/ScriptDatabases.cs` (`IScriptDatabases` + `ScriptDatabases`)
- Modify: `src/FireStudio.App/Shell/IDialogService.cs`, `DialogService.cs`, `ChoiceDialog.xaml`, `ChoiceDialog.xaml.cs` (an optional "type to confirm" field)
- Modify: `src/FireStudio.App/App.xaml.cs` (register `IScriptDatabases`, singleton)
- Modify: `tests/FireStudio.App.Tests/Support/Fakes.cs` (`FakeDialogService.ConfirmTyped` scripted answer and recorded calls; check the fake's existing pattern for `Choose`)
- Modify: `Strings.resx`
- Test: `tests/FireStudio.App.Tests/Connections/ScriptDatabasesTests.cs`, `tests/FireStudio.App.Tests/Theming/DialogChromeTests.cs` (the typed variant renders), a `ChoiceDialog` view test for the typed field

**Interfaces — produce:**
```csharp
// IDialogService: asks for something that cannot be undone by having the user type `expected`
// (e.g. a database's name); the Danger button is enabled only when the text matches exactly.
bool ConfirmTyped(string title, string message, string expected, string confirmLabel);

// A database a script moved to, and the name to show for it.
public sealed record ScriptDatabase(ActiveConnection Connection, string Name);

// CONNECT, CREATE DATABASE and DROP DATABASE for scripts, through the app's own connections.
public interface IScriptDatabases
{
    // Asks first; reuses an open connection to the same database and user, or a saved connection
    // (its remembered password when the script gives none); asks through the Connect dialog when a
    // remote password is missing. Null if declined. Throws CoreException when Firebird refuses.
    Task<ScriptDatabase?> ConnectAsync(ScriptConnectRequest request, CancellationToken ct);
    // Asks first, creates and connects, then offers to save the connection: "Save", "Save with
    // password", "Don't save" (a script's password is never saved silently). Null if declined.
    Task<ScriptDatabase?> CreateAsync(ScriptCreateRequest request, CancellationToken ct);
    // Asks for the database name to be typed; disconnects it everywhere in the app (other tabs are
    // asked through ConnectionManager's usual disconnect confirmation; false if any says no); drops
    // it through a fresh session with the same settings. On CoreException it reconnects the database
    // as it was (same saved id and production flag) and rethrows.
    Task<bool> DropAsync(ActiveConnection connection, string name, CancellationToken ct);
}
```

**`ScriptDatabases`** uses `IDialogService`, `IDatabaseConnector`, `ConnectionCoordinator`, `ConnectionManager`, `SavedConnections` and `ICredentialProtector`. Read `ConnectionCoordinator.ConnectAsync(SavedConnection)` (`Connections/ConnectionCoordinator.cs:53-91`) and `ConnectionManager.Disconnect` / `ConfirmDisconnect` (`ConnectionManager.cs:55-95`) before writing it. Connection details:
- **Matching:** `DatabaseLocation.SameAs` plus the user, case-insensitively.
- **The question:** `Choose(Script_ConnectTitle, …, new DialogChoice(Script_ConnectChoice, Primary))`.
- **Missing user:** `request.Current?.Settings.User ?? "SYSDBA"`.
- **Display name:** the saved connection's name, else the file name without extension.

- [x] **Step 1: Failing tests** with fakes (`FakeConnector`, `FakeDialogService`, real `ConnectionManager` / `SavedConnections` over a temp store, as the existing coordinator tests do; find them with `Grep "new ConnectionCoordinator"`):
  - Connect:
    - declined → null;
    - an already open match → it is reused, no new session;
    - a saved match with a remembered password → connects with it;
    - a saved match, script password given → uses that and does not change the saved one;
    - a remote target with no password → Connect dialog prefilled;
    - CoreException passes through.
  - Create: declined; created, then each of the three save choices → the saved-connection state (password stored only with "Save with password").
  - Drop:
    - a typed mismatch or cancel → false and nothing disconnected;
    - another tab refuses the disconnect → false;
    - success → the session's `DropDatabaseAsync` is called and the connection is gone from the manager;
    - a drop failure → reconnected with the same saved id and production flag, and rethrown.
  - The typed dialog: the button is disabled until the text matches; Enter does nothing while it's disabled.
- [x] **Step 2: Build; fails.**
- [x] **Step 3: Implement.** The `ChoiceDialog` field takes colours and sizes from the theme (`ThemeRulesTests` will check) and has a `Placeholder.Text` hint.
- [x] **Step 4: Build and test.**
- [x] **Step 5: Commit** — `App: CONNECT, CREATE DATABASE and DROP DATABASE for scripts, and the type-to-confirm dialog`

---

## Task 12: Editor — Run goes through the engine

**Files:**
- Modify: `src/FireStudio.App/Features/SqlEditor/SqlEditorViewModel.cs`: `RunAsync` (`:401-617`), `EndTransactionAsync` (`:235-267`, gains a `confirm` parameter), `TakesRowLocks` (`:620-632`, removed in favour of `ScriptCommands.TakesRowLocks`), the constructor (optional `IScriptDatabases? scriptDatabases = null`)
- Create: `src/FireStudio.App/Features/SqlEditor/SqlEditorViewModel.Run.cs` (partial: `RunAsync` moves here, plus the nested `EditorScriptConnection : IScriptConnection` and `EditorScriptHost : IScriptHost`)
- Modify: `src/FireStudio.App/Shell/ShellViewModel.cs` (pass `IScriptDatabases` into every `new SqlEditorViewModel(…)`; inject it into the shell's constructor)
- Test: the existing `tests/FireStudio.App.Tests/Features/SqlEditor/SqlEditorViewModelTests.cs` (and the other SqlEditor tests) **must pass**, changing only the `Strings.SqlEditor_X` → `Strings.Script_X` references for messages that moved (same wording). New: `SqlEditorRunScriptCommandsTests.cs`

**Mapping today's Run onto the engine:**
- **Source:** compute the statements exactly as today (`:407-417`) and pass `new ScriptSource.Statements(statements, text, FilePath is null ? null : Path.GetDirectoryName(FilePath))`, so nothing is re-split. That keeps a caret statement inside a `SET TERM ^` block intact.
- **Options:** `Mode = AutoCommit ? EachStatement : OneTransaction`, `OnError = Stop`, `IgnoreHarmlessErrors = false`, `AtEnd = LeaveOpen`, `WarnDmlOnNewObjects = false`, `Isolation = this.Isolation`, `RowsPerResult = MaxRows`, `MaxResults = 1`.
- **Connection:** `EditorScriptConnection` over the view model:
  - `RunAsync` → `Connection.Editor.OpenQueryAsync`.
  - `BeginAsync(iso)` → `Isolation = iso; SetAutoCommit(false); await BeginTransactionAsync(iso, ct)` (that is what SET TRANSACTION does today, `:503-504`).
  - `RunInTransactionAsync` → `_transaction!.OpenQueryAsync(sql, maxRows, ddl, ct)`, then `_transactionStatements++`; `_transactionHadDdl |= !ddl && cursor.First.StatementType == ResultStatementType.Ddl`; `TransactionChanged()`.
  - `CommitAsync` / `RollbackAsync` → `EndTransactionAsync(commit, retain, confirm: false)`, mapped to the interface's contract: throw the `CoreException` instead of setting `ErrorMessage`. Move the ErrorMessage setting into the commit button path (`EndOnRequestAsync`), so the Commit / Roll Back buttons still show it.
- **Host:** `EditorScriptHost`:
  - `ConfirmProductionRunAsync` → `true` unless `AutoCommit && analysis.Counts.ChangingData > 0`, in which case `ConfirmProduction(SqlEditor_ProductionRunPrompt, SqlEditor_RunAndCommitChoice)` (today `:427-432`; declined → `Summary = SqlEditor_NotRun`).
  - `ConfirmProductionCommitAsync` → `ConfirmProduction(SqlEditor_ProductionCommitPrompt, SqlEditor_CommitChoice)`.
  - `ChooseAtEndAsync` → only reached before CONNECT/CREATE/DROP (AtEnd is LeaveOpen): `Choose(SqlEditor_OpenTransactionTitle, Script_EndBeforeMovePrompt, Commit (Primary), Roll back)`.
  - `DecideOnErrorAsync` → never called (OnError Stop); return `Stop`.
  - `ConfirmOneTransactionAsync` → never called; `RunAnyway`.
  - `ConnectAsync` / `CreateDatabaseAsync` → `IScriptDatabases`, then `MoveTo(db.Connection, db.Name)` and return a new `EditorScriptConnection`. Without `IScriptDatabases` (tests that do not pass one) → `Refused`-style failure (`Script_NotAvailableHere`).
  - `DropDatabaseAsync` → `IScriptDatabases.DropAsync(Connection, DatabaseName)`.
  - `OpenInputAsync` → `new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true)`, the same decoding as `Load` (`:851-860`); encoding detection is Milestone 4.
  - `OnStatement` → today's `Record(...)` (`:1163`) for history, with this mapping:
    - Rows → Rows(count), Affected → Affected(count), Executed / Committed / RolledBack / TransactionStarted → Executed;
    - Failed with `Error != null` → Failed(message), Cancelled → Cancelled;
    - Noted / Declined / Refused / Ignored → not recorded (today a lone COMMIT under auto-commit is not recorded, `:461-465`).
  - `OnResult` → keep the latest as `shown`.
  - `OnProgress` → nothing.
- **After the run:** reproduce `:576-616` from the outcome:
  - `finally`: `IsRunning = false`, dispose `_stop`, `_checker.Forget()`, `ScheduleCheck()`, and `if (outcome.DdlCommittedOnItsOwn) connection.NotifySchemaChanged()`.
  - `ShowResult(outcome.LastRows)`. Keep `outcome.OpenCursor` as `_cursor` under today's conditions (`!_isDisposed && Connection is not null`), else dispose it. Set `HasMoreRows`.
  - **ErrorMessage:**
    - for `FirstFailure` whose command is Commit/Rollback, or with only one statement → `FirstFailure.Message`;
    - for engine-made failures (Error null) → `FirstFailure.Message`;
    - otherwise `SqlEditor_StatementFailed` with `Completed + 1`, the count and the message.
    - Raise `ErrorPositionFound` with `FirstFailure.ErrorOffset`.
  - **Summary:**
    - the lone-statement note rules (`:603-609`): NothingToEnd → `SqlEditor_AutoCommitNothingToEnd` without time; Committed / RolledBack / TransactionStarted → their note with time;
    - else Cancelled / CancelledAfter(Completed, count) / Failed / `Describe(Completed, single ? LastRows : null)`, all with `FormatElapsed`.
- **New behaviour** (tests in `SqlEditorRunScriptCommandsTests.cs`):
  - `SET SQL DIALECT 3` and `SHOW TABLES` run → nothing sent to Firebird, the summary counts them as done.
  - `SET AUTODDL ON` with auto-commit off makes a following `create table` commit on its own: the transaction chip does not count it, and the explorer's `SchemaChanged` fires at the end of the run.
  - `GRANT` under auto-commit raises `SchemaChanged`.
  - CONNECT with a fake `IScriptDatabases` moves the tab (Target, Connection, Title) and the next statement runs there.
  - A CONNECT while a transaction with work is open asks Commit/Roll back first.
  - CREATE DATABASE likewise.
  - DROP DATABASE on a production connection is refused and nothing is asked.
  - DROP DATABASE elsewhere calls `DropAsync`, and afterwards the tab is detached.
  - INPUT relative to the tab's file runs the file's statements (temp files); with no file → `Script_InputNeedsFullPath`.
  - SHELL is refused.

- [x] **Step 1:** Run the SqlEditor tests before touching anything; all green (321 tests).
- [x] **Step 2: Failing new tests** (`SqlEditorRunScriptCommandsTests.cs`).
- [x] **Step 3: Implement the port.**
- [x] **Step 4: Build and run the full suite.** Every pre-existing test passes, changing only the moved string names. Investigate any other difference as a port bug, never by changing the test's expectation.
- [x] **Step 5: Commit** — `Editor: Run goes through the script engine; isql commands, CONNECT, CREATE/DROP DATABASE and INPUT work in Run`

**Implementation note:** the editor adapter tracks auto-committed DDL on every database visited during a run and notifies those databases after the run. `ScriptRunOutcome.Total` uses the analyzer's known total when available, so cancellation and failure summaries retain the full script count.

---

## Task 13: Docs, finish and ship

- [x] **`docs/architecture.md`:**
  - A new **Scripts** section: the engine in `Features/Scripts/`; `ScriptReader` (split rules shared with `SqlScript`); `ScriptAnalyzer`; `ScriptRunner` with its modes, policies, end-of-run rules, log cap and progress; `IScriptConnection` / `IScriptHost`, and why the runner owns no Firebird objects; `HarmlessErrors` with the measured codes; the editor's Run on the engine (the options it uses); `IScriptDatabases`; `ConfirmTyped`.
  - The Connections section: `DropDatabaseAsync`.
  - The core section: `Connection::drop`.
  - The tests section: `WpfTracing`.
- [x] **`docs/project-layout.md`:** `Features/Scripts/` and its files, `Connections/ScriptDatabases.cs`, `SqlEditorViewModel.Run.cs`, the new test folders, `Support/WpfTracing.cs`.
- [x] **`roadmap.md`:**
  - Tick the Engine sub-item under Script executive and add what it covers: "the SQL editor's Run goes through the engine; DROP DATABASE".
  - Move the "**Next:**" marker to the `feature/script-editor` sub-item.
  - Update "Where things stand" → Next up: the script editor.
- [x] **The repo copy of this plan:** boxes ticked; "Measured" filled in.
- [x] **Build and test Debug and Release** (`eng\build.cmd Release x64`, `./eng/run-tests.ps1 -Configuration Release`).
- [x] **Commit:** `Docs: the script engine in the architecture notes, project layout and roadmap`.
- [ ] **Ship** (the user asked for the engine and the flaky-test fix to ship together):
  - `git switch main`;
  - `git merge --no-ff feature/script-engine -m "Merge feature/script-engine: the script engine; the SQL editor's Run goes through it"`;
  - `git push origin main`;
  - `git branch -d feature/script-engine`.

---

## Verification (end to end)

1. **Automated:** `cmd /c "eng\build.cmd Debug x64"`, then `./eng/run-tests.ps1 -Configuration Debug`. Both suites green; the app suite green 5 runs in a row (the flaky fix). The same for Release.
2. **By hand in the app** (the `run` skill, or start `src/FireStudio.App/bin/x64/Debug/net10.0-windows/FireStudio.exe`):
   - a. Open a SQL tab on a test database, select a script with `create table …; insert …; select …;` and press Ctrl+Enter. The result, summary, history and explorer refresh look as before.
   - b. Run `SET SQL DIALECT 3; SHOW TABLES; select 1 from rdb$database;` → the select's result shows and the summary counts 3 done.
   - c. With auto-commit off: `SET AUTODDL ON; create table x2 (id int);` → the explorer shows `X2` at once, and the chip does not count the DDL.
   - d. `CREATE DATABASE 'C:\temp\fs-script-test.fdb' user 'SYSDBA';` → asked, created, offered to save; the tab moves to it. Then `DROP DATABASE;` → asked to type the name; the file is gone and the tab is detached.
   - e. A saved `.sql` file that INPUTs a sibling file runs both.
   - f. On a database marked production, `DROP DATABASE;` is refused.
3. **Repo:** `git status` clean, `main` in sync with `origin/main`, the branch deleted.
