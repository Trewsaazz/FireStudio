# Architecture

This document explains how FireStudio is put together: the three layers, how a request travels
through them, and the rules each layer follows. For where individual files live, see
[project-layout.md](project-layout.md). For a step-by-step recipe, see
[adding-a-feature.md](adding-a-feature.md). Every doc is listed in [README.md](README.md).

> **Agents:** to find a type, member or file, use the code graph first (`graphify def NAME`,
> `graphify outline FILE`, `graphify query "..."`), then read the source it points to.
> See [README.md](README.md#the-code-graph).

## The three layers

```
┌───────────────────────────┐   ┌───────────────────────────┐   ┌───────────────────────────┐
│ FireStudio.App            │   │ FireStudio.Bridge         │   │ FireStudio.Core           │
│ C# · WPF · .NET 10        │──▶│ C++/CLI                   │──▶│ native C++20              │──▶ fbclient.dll ──▶ Firebird
│                           │   │                           │   │                           │    (server or embedded)
│ views, view models, DI,   │   │ ref classes that mirror   │   │ all database logic;       │
│ docking, settings, files  │   │ core types; converts      │   │ the only code that talks  │
│                           │   │ values and exceptions     │   │ to the Firebird OO API    │
└───────────────────────────┘   └───────────────────────────┘   └───────────────────────────┘
       FireStudio.exe                FireStudio.Bridge.dll            FireStudio.Core.lib (static)
```

| Layer | Knows about | Must not know about |
| ----- | ----------- | ------------------- |
| **Core** | Firebird's OO API (`firebird/Interface.h`), the C++ standard library | .NET, WPF, the bridge |
| **Bridge** | The core's *public* headers (`include/firestudio/core/*.h`), .NET types | Firebird headers, WPF, view models |
| **App** | Bridge types (`FireStudio.Bridge` namespace) | Native code, Firebird types |

### Why split it this way

- **Core in native C++** keeps the hot paths (fetching and converting rows, reading BLOBs) fast
  and makes the database logic testable on its own, with no .NET runtime involved. It could be
  reused by a command-line tool later (see Phase 7 of the [roadmap](roadmap.md)).
- **A thin bridge** confines C++/CLI, which is awkward to write and debug, to data conversion.
  It contains no logic of its own: if a bridge function does more than convert arguments, call
  the core and convert the result, that logic belongs in the core.
- **WPF on top** gives a native Windows UI with mature tooling, data binding and MVVM.

## FireStudio.Core (native C++20)

Static library in `src/FireStudio.Core`. Public API in `include/firestudio/core/`, implementation in `src/`.

| Header | Provides |
| ------ | -------- |
| `runtime.h` | `initialize()`: loads `fbclient.dll` once at startup |
| `connection.h` | `Connection` (attach, create, drop, `info()`, `execute()`, `get_execution_plan()`), `Transaction` (multi-statement; `TransactionOptions` has isolation, read-only and a lock wait in seconds) |
| `query.h` | `Value` (a `std::variant` of every value kind), `Column` (with its character set id, which the debugger reads to type a variable), `QueryResult`, `Parameters`, `QueryOptions::exact_reads` (no read-ahead: the cursor fetches only the rows asked for, so a client that stops fetching stops the engine; the debugger pauses a run this way) |
| `metadata.h` | `list_objects()` for the Explorer, `search_metadata()` for catalog text, `get_primary_key_columns()`, `get_foreign_key_columns()` |
| `schema.h` | `describe_table()`, `describe_procedure()`, `describe_trigger()` and the other `describe_*()` for the object editors; `get_schema_outline()` for SQL completion and the query builder: every relation with its columns and primary key, every callable routine (package members included) with its parameters, the packages and every foreign key, in six queries |
| `dependencies.h` | `get_dependencies()`: what an object uses and what uses it, for the Dependencies panel |
| `properties.h` | `get_database_properties()`: engine, ODS, character set, size, state and transaction markers, for the properties document (Firebird 4+ only fields are optional) |
| `error.h` | `Error` with an `ErrorKind`: the only exception type the core throws |
| `log.h` | `set_log_sink()` / `log()`: routes log messages to the host |
| `version.h` | `version()` |

Key rules:

- **Firebird stays private.** Only files under `src/firebird/` include `firebird/Interface.h`
  (`client.*` loads the library; `statement.*` prepares, binds, executes and fetches). Public
  headers never expose a Firebird type, so the bridge compiles without the Firebird headers.
- **Values are typed, not stringly.** Rows come back as `Value` variants; `ColumnKind` tells callers
  which alternative a column uses. Exact numbers that do not fit 64 bits (scaled NUMERIC, INT128,
  DECFLOAT) are kept as Firebird's own text, so no digit is lost.
- **Parameters are text.** `?` placeholders take UTF-8 strings (or `std::nullopt` for NULL), and
  Firebird converts each to its real type. This keeps the binding code small and puts type
  conversion in the one place that knows the column types exactly: the server. Two exceptions
  carry bytes instead: a parameter whose target is a **BLOB** is written into a new blob first
  (any length; text blobs are transliterated from UTF-8 to the column's character set), and
  **CHARACTER SET OCTETS** strings are sent unconverted. Other parameters are limited to 32765 bytes.
- **Connections serialize.** A `Connection` (and the `Transaction`s it starts) may be used from any
  thread, one call at a time; an internal mutex serializes them.
- **Cancel.** `Connection::cancel()` may be called from any other thread while `execute()` runs:
  it raises Firebird's cancel (`cancelOperation(fb_cancel_raise)`), and that `execute()` throws
  `Error(Cancelled)`. It only acts while a statement and its own transaction run (not the type
  lookups after the commit, so a committed statement is never reported as cancelled), and after
  such a statement the core drops a cancel that landed too late (disable + enable), so it never
  fails the next statement. `execute()` also takes a per-call stop flag (`stop`): set it, then call
  `cancel()`, and a stop that comes just before the statement starts is not lost.
- **Open queries.** `Connection::open_query()` runs a statement like `execute()` but, for a SELECT
  with more than `max_rows` rows, keeps its cursor and its own read-committed transaction open in a
  `QueryCursor`: `fetch()` reads the next batch exactly where the last one stopped, and the query
  commits once every row is read or on `close()`. `execute()` is `open_query()` plus `close()`.
  Fetches take the connection's mutex like any call and are cancelled the same way. A fetch checks
  its stop flag between rows (Firebird's cancel does not stop a cursor read row by row) and then
  returns the rows read so far with the query still open; a fetch that Firebird itself interrupted,
  or that failed, ends the query (rolled back). Closing the connection ends its open
  queries first; a `QueryCursor` may outlive its connection and then reports that it is closed.
- **Errors are for users.** `Error::what()` is a readable UTF-8 message (usually Firebird's own
  status text), shown to the user as is. `ErrorKind` is `Connection`, `Database`,
  `InvalidArgument`, `Cancelled` or `Internal`. An error from Firebird also keeps what Firebird said
  in codes, for code that has to tell errors apart (the script runner's "harmless" DROP errors):
  `codes()` (the status vector's GDS codes, in order), `sqlcode()` and `sqlstate()`, read in
  `throw_error` (`isc_sqlcode` and `fb_sqlstate` are looked up in fbclient when it loads).
- **Statement type.** `QueryResult::statement_type` is what Firebird prepared the statement as
  (`StatementType`: select, insert, DDL, execute procedure, …). Firebird reports `SELECT … WITH
  LOCK` as a plain select. `OpenStatement` prepares in one transaction and starts in another, so
  `QueryOptions::ddl_in_own_transaction` can run a statement that prepares as DDL (or SET
  GENERATOR) through a `Transaction` in a transaction of its own that commits at once — isql's
  AUTODDL — leaving the explicit transaction as it was. Measured on both engines
  (`script_engine_tests.cpp`): DML cannot use a table or column created in its own transaction
  until that commits, while DDL may build on such DDL (indices, keys, routines).
- **Creating databases.** `Connection::create(parameters, CreateOptions)`: dialect 3, the page
  size, and a default character set apart from the connection's (`CreateOptions::default_charset`).
- **Dropping databases.** `Connection::drop()` rolls back its own open work, drops the attached
  database and detaches. If another attachment prevents the drop, Firebird reports GDS codes
  `335544510` and `335544453`; this connection remains open and usable. A drop after close fails
  with `InvalidArgument`. These outcomes were measured on Engine13 and Engine12.
- **Transactions.** `Connection::execute()` runs one statement in its own transaction and commits
  it. `Connection::begin_transaction(options)` returns a `Transaction` for several statements that
  must succeed or fail together; destroying it without `commit()` rolls back. `TransactionOptions`
  picks the isolation (read committed, snapshot, snapshot table stability) and read-only; every
  transaction is `nowait`, so a statement that meets another transaction's uncommitted change fails
  at once instead of hanging. `Transaction::execute()` and `open_query()` take a stop flag and the
  connection's `cancel()` like the connection's own; a statement that fails or is cancelled undoes
  only itself (Firebird's statement savepoint), and the transaction keeps its earlier work. A
  query opened in a transaction never commits anything; `commit()`/`rollback()` end the
  transaction's open queries first. The connection tracks its open transactions: closing it rolls
  them back, and a `Transaction` may outlive it (its calls then fail with `InvalidArgument`).
- **Dependencies are reported as the user sees them.** Firebird records most in
  `RDB$DEPENDENCIES`, but under its own names: a CHECK constraint is a `CHECK_n` trigger, a
  computed column an `RDB$n` field, a call into a package the routine with its package. The core
  maps these back to the table (with the constraint or column as `via`) and the package (with the
  routine in `parts`). It adds what that table does not record: foreign keys
  (`RDB$REF_CONSTRAINTS`), columns based on a domain, a trigger's or index's table. Each entry says
  how it arises (`DependencyKind`), from the dependent's side.

## FireStudio.Bridge (C++/CLI)

A mixed-mode DLL in `src/FireStudio.Bridge` that links the core statically and exposes .NET types in
the `FireStudio.Bridge` namespace.

| Managed type | Wraps / mirrors |
| ------------ | --------------- |
| `CoreRuntime` | `initialize()` plus the log sink (`CoreLogHandler` delegate) |
| `DatabaseConnection` | `Connection` (Open, Create, GetDetails, Execute, ListObjects, BeginTransaction, GetPrimaryKeyColumns, GetForeignKeyColumns, GetDependencies, Describe…) |
| `DependencyList`, `DependencyInfo`, `DependencyKind` | `Dependencies`, `Dependency`, `DependencyKind` |
| `DatabaseTransaction` | `Transaction` (`OpenPausedQuery`: a query with exact reads and no first batch, for the debugger) |
| `ConnectionSettings`, `DatabaseDetails`, `DatabaseObjectInfo` | the matching core structs |
| `QueryResultData`, `ResultColumn`, `ResultColumnKind`, `ResultStatementType` | `QueryResult`, `Column`, `ColumnKind`, `StatementType` |
| `CoreException` (`Kind`, `GdsCodes`, `SqlCode`, `SqlState`), `CoreErrorKind` | `Error`, `ErrorKind` |

Conventions:

- **Every call into the core is wrapped** in `try { … } catch (const std::exception& e) { throw ToManagedException(e); }`
  (see `CoreErrors.h`), so a native exception never reaches .NET raw.
- **Strings** cross as UTF-8 ↔ `System::String` through `Interop.h`.
- **Parameters** are converted once too (`ToNativeParameters`): `string` → UTF-8 text, `byte[]` →
  raw bytes, `null` → NULL.
- **Values** are converted once, in `QueryResultConversion.cpp`: `bool`, `long`, `decimal` (or
  `string` when too large), `double`, `string`, `DateOnly`, `TimeOnly`, `DateTime`, `byte[]`,
  and `null` for SQL NULL. `ResultColumnKind` documents which .NET type each kind uses.
- **Ownership:** ref classes own their native object and delete it in both the destructor
  (`Dispose`) and the finalizer.
- **Blocking:** bridge calls are synchronous. Moving them off the UI thread is the app's job.

## FireStudio.App (WPF, .NET 10)

The executable, `FireStudio.exe`, in `src/FireStudio.App`. MVVM with
[CommunityToolkit.Mvvm](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/) source
generators (`[ObservableProperty]`, `[RelayCommand]`), dependency injection with
`Microsoft.Extensions.DependencyInjection`, docking with AvalonDock, the SQL editor on
[AvalonEdit](https://github.com/icsharpcode/AvalonEdit) (MIT).

### Startup (`App.xaml.cs`)

1. Build the service provider: logging, connection services, licensing (`ILicenseService`), shell,
   tool panels. Everything is a singleton and validated on build, so a missing registration fails
   immediately.
2. Install the `ErrorHandler` (catches UI-thread, background-thread and unobserved-task errors).
3. `CoreRuntime.Initialize(...)`: loads `fbclient.dll` and attaches the core's log sink. If this
   fails the error is shown and the app exits.
4. Show `MainWindow`, whose `DataContext` is the `ShellViewModel`.

On exit: disconnect every database (`ConnectionManager.Dispose`), detach the core log sink, then
dispose the provider, which flushes the log files.

`FireStudio.exe --safe-mode` opens the default workspace and bypasses the configured startup
behavior. `ShellViewModel` disables workspace restoration and session writes for that process,
including the timer and final save. The status bar indicates safe mode, and exiting asks before
discarding new unsaved SQL or query builders. A later normal launch reads the original saved session.

### The shell

- **`ShellViewModel`** owns the two pane collections AvalonDock binds to: `Tools` (Explorer,
  Output, Dependencies, Query History) and `Documents` (the welcome page, SQL editors, query builders, table data, object editors, properties). It opens
  documents, reuses a tab if the same object is already open (including `INPUT` files opened from a script log at a specific line), and closes a database's tabs when
  it disconnects; SQL editors stay open, keeping their text, and run again once that database is
  connected again. Closing a running or paused SQL tab stops its run before checking transactions/unsaved changes, and quitting asks first when a tab has unsaved, unapplied or uncommitted work. `WindowProgressState` and `WindowProgressValue` aggregate script progress across active or background SQL tabs for `MainWindow`'s `TaskbarItemInfo`, while `AttentionRequested` triggers Win32 `FlashWindowEx` when the window is inactive.
- **`PaneViewModel` → `ToolViewModel` / `DocumentViewModel`**: base classes for anything docked.
  `ContentId` is the stable id AvalonDock uses for layouts; documents raise `CloseRequested` and expose `Icon` (`DocumentIcon`), `HasUnsavedChanges` (shown as a dirty dot in `Docking.xaml` instead of the close button), `StatusCursorText`, and `StatusQueryText`.
  Documents also expose `IsPinned`. The shell keeps pinned documents at the start of its collection,
  excludes them from bulk close, and saves the pin state with SQL and query-builder sessions.
  `ToolLayoutStrategy` orders the actual AvalonDock tab models within each document pane, and
  `Docking.xaml` renders the pin indicator.
- **The title bar** is the app's own (`WindowChrome` in `MainWindow.xaml`): the logo, the menu,
  a search pill (`CommandPaletteButton`) that opens the command palette (`Ctrl+K` / `Ctrl+Shift+P`),
  a chip with `ShellViewModel.ActiveConnectionName` and the window buttons (`Button.Caption` in
  `Theming/Controls/Window.xaml`). `MainWindow.xaml.cs` keeps what the standard frame did for free:
  padding while maximised, and Windows 11 Snap Layouts, by reporting the maximise button as
  `HTMAXBUTTON` from `WM_NCHITTEST` and handling its hover (`Chrome.IsHot`) and click itself.
  `CommandPaletteView` (`CommandPaletteOverlay`) sits over the main shell inside `Root` when open.
- **The activity bar** (left of the docking area in `MainWindow.xaml`) lists `ShellViewModel.Tools`
  as toggle buttons bound to each tool's `IsVisible`; a new tool panel needs only its icon added to
  the `ContentId` triggers there. The Preferences gear (`PreferencesButton`, style `Button.Activity`)
  is pinned at the bottom of the same bar, like VS Code's: a command button, not a toggle, bound to the
  `tools.preferences` command (so it opens the dialog exactly as Ctrl+, does), with its tooltip and
  accessible name from `ShellViewModel.PreferencesTooltip` ("Preferences (Ctrl+,)"). Preferences has no
  menu entry; the Tools menu went with it, and a later feature can bring it back when it has items.
- **The status bar** follows the same database as the title bar chip: a dot (neutral, or success
  while connected) and `ShellViewModel.StatusText` (name, server version, ODS and character set, or
  Ready), a warning-coloured "Transaction open" while the active SQL editor holds an open
  transaction (`IsActiveTransactionOpen`, kept up to date by watching that editor's `IsInTransaction`),
  and right-aligned cursor/query telemetry (`StatusQueryText`, `StatusCursorText`) from the active document alongside `AppVersion`.
- **`PaneTemplates.xaml`** maps each view model type to its view with implicit `DataTemplate`s,
  so view models never reference views.
- **`IDialogService`** is how view models open dialogs (Connect, confirmations) without touching
  windows, which keeps them testable. Questions use the themed `ChoiceDialog` (a button per
  choice, then Cancel); `Confirm` is one of those with a danger-styled Yes and No as its cancel
  button, so no confirmation shows the unstyled Windows message box.

### Commands

Every menu item, toolbar button and shortcut goes through the **`CommandRegistry`**. A command is
registered once with a stable id, display text and optional `KeyGesture`
(`Commands.Register("view.output", Strings.Command_ViewOutput, …)`), and XAML binds to it by id:
`{Binding Commands[view.output]}`. Key bindings are generated from the registry, so menus and
shortcuts can never drift apart. `Keymaps.Apply` applies the active `KeymapPreset` (`FireStudio`,
`IbExpert`, or `VsCode`) plus any per-command `KeymapOverrides` from `settings.json` in one batch
(`CommandRegistry.ApplyGestures`), and `SqlEditorView` / `QueryBuilderView` sync their document-local
bindings to `CommandRegistry` when hosted in `MainWindow`.

Commands that belong to one document (the table grid's Commit, Refresh, …) are plain
`[RelayCommand]`s on that document's view model.

### Connections

```
ConnectDialog ─▶ ConnectionCoordinator ─▶ IDatabaseConnector ─▶ IDatabaseSession ─▶ ConnectionManager
                 (the connect workflows)   (FirebirdConnector)   (one open database)   (all open sessions)
```

- **`IDatabaseSession`** is the app's view of one open database: `ExecuteAsync` (parameters are
  `string`, `byte[]` or `null`),
  `ListObjectsAsync`, `GetPrimaryKeyColumnsAsync`, `GetForeignKeyColumnsAsync`, `BeginTransactionAsync`. The real
  implementation (`FirebirdConnector.Session`) wraps a `DatabaseConnection` and runs every call
  with `Task.Run`, so **the UI thread never blocks on the database**. Tests use `FakeSession`.
  Cancelling the token given to `ExecuteAsync` stops the statement in Firebird
  (`DatabaseConnection.Cancel`) and ends the task with `OperationCanceledException`.
  `OpenAnotherAsync` opens a second connection to the same database with the same settings.
  Schema comparison uses one such attachment per side so the main sessions stay responsive.
  Data Pump also uses dedicated attachments. Clearing and copying share one target transaction.
  `OpenQueryAsync` returns an `IQueryCursor` (bridge `QueryCursor`) for reading a large result in
  batches. `IDatabaseConnector.CreateDatabaseAsync` creates a database (page size, default character
  set) and connects to it. `DropDatabaseAsync` drops the attached database and closes that session;
  when Firebird refuses, the session stays usable and the `CoreException` propagates. A transaction's
  `OpenQueryAsync(sql, maxRows, ddlInOwnTransaction, …)`
  commits a DDL statement on its own (isql's AUTODDL); `EditorTransaction` has the same overload.
- **`EditorConnection`** (`ActiveConnection.Editor`) is the SQL editors' own connection to a
  database, opened on their first Run and closed on disconnect. Every editor tab on the database
  shares it, one statement at a time. Because it is separate, Stop cancels only editor statements,
  and a long query does not hold up the explorer or the data grids. Disposing it (on disconnect)
  cancels a running statement and returns at once; the session closes once that statement has
  ended (`Closed`), and on exit `ConnectionManager.Dispose` waits for that before the core shuts down.
  Its `OpenQueryAsync` hands out cursors whose fetches take the same turns and cancel the same
  way; disposing one closes it in the background once the connection is free (`WhenReleased`;
  a query that is already finished is released at once).
  `BeginTransactionAsync` hands out an `EditorTransaction`: one SQL tab's own transaction on the
  shared editor connection (Firebird allows several per attachment), so tabs never commit each
  other's work. Its statements, queries, commit and rollback take the same turns; disposing it rolls
  back in the background; disconnecting loses it (`IsLost`: Firebird rolled it back).
  The SQL editor's auto-commit switch (on by default) chooses between the two: on, each statement
  runs in its own transaction; off, Run works in the tab's `EditorTransaction` (isolation chosen in
  the toolbar) until Commit or Roll Back. Typed `COMMIT`, `ROLLBACK` and `SET TRANSACTION` are
  carried out by the editor (`TransactionStatement`), never sent raw. Closing the tab, disconnecting
  (`ConnectionManager.ConfirmDisconnect`, set by the shell) and quitting ask to commit or roll back
  an open transaction first. On a saved connection marked production (`SavedConnection.IsProduction`,
  mirrored live on `ActiveConnection.IsProduction`), committing asks first, and so does an
  auto-commit run that changes data.
  The SQL editor keeps the shown result's query open while it has more rows (Load more / Load all)
  until the next Run, the tab closes, the database disconnects or every row is read. Meanwhile its
  read-committed transaction holds back garbage collection, and the tables it reads stay in use: a
  DROP or ALTER of them, from anywhere, fails until it closes. So in a script only the last
  statement's result stays open (each is closed before the next statement runs), and a
  SELECT ... WITH LOCK never stays open (its row locks would stay held). Sorting, filtering and copying work on
  the rows loaded (`ResultComparer`, `ResultExport`).
- **`CheckerConnection`** (`ActiveConnection.Checker`) opens a separate attachment on first use and
  serializes syntax checks, estimated plan requests and metadata searches. Explain Plan uses `SqlScript`
  to pick one selected statement or the statement at the caret. `GetExecutionPlanAsync` calls through the bridge
  to Core, which prepares in a read-only transaction, copies both Firebird plan strings, frees the
  statement and rolls back. The editor keeps its transaction and results. The dialog shows the detailed
  plan and scan counts when available and lets the user view and copy either format. Closing the
  dialog or its tab, or changing the connection, cancels queued requests. The viewer discards
  results from a prepare already underway.
- **`SchemaCache`** (`ActiveConnection.Schema`) keeps a database's schema outline for SQL
  completion and the query builder: read on the main session the first time a tab asks, then kept. A failed read is
  not tried again for 30 s. **`ActiveConnection.NotifySchemaChanged(type)`** empties it and raises
  `SchemaChanged`, which the shell answers by reloading the explorer's opened folders of that type
  (all of them when the type is not known). It is raised after an object editor's Apply, after a
  drop, and by a SQL tab after DDL is committed (an auto-commit run, or the end of a transaction
  that ran DDL), so objects made in SQL show in the explorer and in completion.
- **`ConnectionManager`** owns every open session (several databases can be open at once) and
  raises `Added`/`Removed`. Each is an `ActiveConnection` with a unique `Id`, used for example in
  document content ids.
- **`ConnectionCoordinator`** holds the connect workflows shared by the menu, the explorer and
  the welcome page: ask for details, connect, remember the connection and (encrypted) password.
- **Connection manager** (`ConnectionManagerDialog`/`ConnectionManagerViewModel`) is what the Connect menu,
  welcome page and launcher open: searchable saved profiles with favorites, folders, environment tags,
  connected/recent status, edit/duplicate/delete and connect/disconnect. Its profile editor is shared with
  the credential prompt (`ConnectDialogViewModel`). **Test connection** attaches without adding a tab and
  reports each stage, server version, elapsed time, and authentication and wire status when reported.
  Profiles carry wire encryption, authentication plugins, connect timeout and an optional SSH jump host.
  `ConnectionTransport` opens the forward and owns it for the session's lifetime. The logical connection
  identity stays the configured host, not the forwarded local endpoint. A host key is pinned only after
  the user verifies its fingerprint. Passwords stay DPAPI-protected, and export omits credentials.
- **`IScriptDatabases`** backs the script engine's CONNECT, CREATE DATABASE and DROP DATABASE
  commands. It reuses open or saved connections, asks before creating or moving, and for a drop
  requires the database name to be typed, disconnects matching sessions, and restores the connection
  if Firebird refuses the drop.
- **Persistence:** saved connections in `%APPDATA%\FireStudio\connections.json`, recent connections in
  `%APPDATA%\FireStudio\recent.json` (both via `JsonListFile`). Passwords are encrypted with Windows
  DPAPI (`DpapiCredentialProtector`, current-user scope) and never stored in plain text.
  The project was called Brezee before; on first start `AppDataFolder.MigrateLegacyData` moves
  `%APPDATA%\Brezee` to the new folder, and the DPAPI entropy keeps its old value so earlier
  passwords still decrypt.
- **The SQL session:** `session.json` (`SqlSessionStore`) keeps the open SQL tabs in order, each as
  a `SqlTabState`: its number, file, text (only when untitled or edited, so an unchanged file is read
  again), caret, auto-commit, isolation, zoom, optional per-tab `ScriptTabOptions` (only when customized), whether it was active, and its database as a
  `SqlEditorTarget` (the saved connection's id, or else server, port, file and user; never a
  password). The shell saves it 2 s after a tab changes (`SessionChanged`, debounced in
  `MainWindow`) and on quit, and restores it at startup; restored tabs wait disconnected and attach
  when their database connects. Quitting therefore never asks about SQL text. Query builder tabs
  are kept the same way in `query-builders.json` (`QueryBuilderSessionStore`): each as a
  `QueryBuilderState` with its number, `SqlEditorTarget`, whether it was active, and its query
  (`QueryModelState`: tables with their columns and positions, joins, output rows, DISTINCT and
  FIRST), so a restored builder shows its query before its database is connected. Table data grids
  (with filter, sort and pin state) and named object editors are kept the same way in
  `workspace-tabs.json` (`WorkspaceSessionStore`) and reopen as `PendingWorkspaceTabViewModel`
  placeholders until their database connects.
- **Preferences:** `settings.json` (`SettingsStore`) holds `AppSettings`: theme, editor font size,
  the density, the startup choices (launcher, reopen the last session, check for updates at startup, `HasSeenWelcomeWindow`), checking SQL as you type, suggesting completions as you type, line numbers and wrapping of long lines in the SQL editor, the formatter's keyword case, the active `KeymapPreset` and per-command `KeymapOverrides`, and the 7 default script options (`ScriptMode`, `ScriptOnError`, `ScriptIgnoreHarmlessErrors`, `ScriptAtEnd`, `ScriptCommitEvery`, `ScriptIsolation`, `ScriptRowsPerResult`). Each change is saved at once and
  raises `Changed`. `SettingsStore.Load` names every setting it reads; `SettingsStoreTests` fails for one that is missing. `App` applies the theme (`AppearanceSettings`) and the shell passes the rest to
  every SQL tab (`ShellViewModel.ApplySettings`), open ones included (updating script defaults on tabs without custom per-tab overrides).
- **Query history:** `history.jsonl` (`QueryHistory`) gets one JSON line per statement a SQL editor
  runs (`SqlEditorViewModel.StatementRan`): its text with passwords hidden (`SqlRedaction`, using the
  lexer), database, time, duration and outcome. Lines are only appended while working; at startup
  the file is cut back to the newest 5,000 entries and damaged lines are dropped.

### Scripts

The UI-free script engine lives in `Features/Scripts/`. Query > Run Script File opens a setup
document that shares the SQL editor's script controls and result presentation. It owns a separate
editor connection and passes a file source to the runner. A file run analyzes and executes against
read-sharing input handles. It stores content fingerprints for in-session Continue and source
navigation. File encoding detection is shared with the editor and an explicit override applies to
the root file. Decoding is strict: bytes the detected encoding cannot represent make opening a file in
the editor fail with an error (never replacement characters), and saving keeps the file's encoding,
offering UTF-8 when edited text no longer fits it. Progress tracks root-file bytes and statement
counts independently.

`OUTPUT` redirects result sets to UTF-8 delimited text in bounded cursor batches. If a write fails
after SQL executes, the runner reports the partial output and settles the transaction without
replaying the statement. Continue requires intact inputs and a compatible transaction. If output was active, Continue
validates its file fingerprint and appends to the verified destination.

`ScriptReader` streams statements while
applying the same terminator, string, comment and PSQL-block rules as `SqlScript`; equivalence tests
keep the reader and editor splitter aligned. `ScriptAnalyzer` counts statements (optionally starting
from a `ScriptPosition` for Run from Caret) and can identify
DML that cannot see objects created earlier in a single transaction. It follows INPUT files without
executing SQL. `ScriptSummaryFormatter` and `ScriptLogExport` format progress/location/summary strings
and export log entries as `.txt` or `.csv` without WPF dependencies.

`ScriptRunner` executes SQL and isql commands through `IScriptConnection`, and asks the host for
questions, files, statement-start notifications (`OnStatementStarting`), and database changes through `IScriptHost`. It owns no Firebird connection or WPF
objects: `SessionScriptConnection` adapts a database session, while the SQL editor supplies an
adapter around its shared editor connection and its tab's transaction. The runner supports
`IsqlCompatible` (AUTODDL), `OneTransaction` and `EachStatement` modes; Pause, Stop and Continue
error policies; commit/rollback/leave-open end behavior; bounded success logs; and throttled
progress. The editor's existing Run uses already-split caret or selection statements, `Stop` on the
first failure, no harmless-error suppression, its selected isolation and row limit, and leaves an
open transaction in the tab.

`HarmlessErrors` only ignores a DROP (or `ALTER TABLE ... DROP`) whose status starts with
`isc_no_meta_update` (`335544351`) and ends with a measured not-found code:
`336397206`, `336397207`, `336068748`, `336068649`, `336068755`, `336068656`, `335544463`,
`336068752`, `336068697`, `336068864`, `336068763`, `336068784` or `336068738`. CONNECT and
CREATE DATABASE use `IScriptDatabases`; DROP DATABASE is refused for production connections and
otherwise uses `IDialogService.ConfirmTyped`, which requires the database name to match exactly.

### Features

Each feature lives in `Features/<Name>/` with its view (`*.xaml`), view model and helpers:

| Feature | What it is |
| ------- | ---------- |
| `Connect` | The Connect dialog (server or local file, save, remember password) |
| `CommandPalette` | Command palette (`Ctrl+K` / `Ctrl+Shift+P`) and Quick Open (`Ctrl+P`): `FuzzyMatcher` scores commands, objects, saved connections and recent databases; `CommandPaletteObjectIndex` caches objects per `ActiveConnection` from `SchemaCache`, loaded Explorer folders and `ListObjectsAsync`, invalidating on `SchemaChanged` and disconnect. |
| `Explorer` | The lazy database object tree with live name filtering (`FilterText`), per-database pinned objects and saved queries (`ExplorerFavouritesStore` in `explorer-favourites.json`), statement template generation (`GenerateSqlRequested`), row counting (`Count rows`), and `Reveal in Explorer`. |
| `FindInTabs` | Bottom tool panel (`Ctrl+Shift+H`, `FindInTabsEngine` + `FindInTabsViewModel`/`View`) for regex/plain-text search and replacement across open SQL and PSQL document tabs with span reveal and read-only protection. |
| `Metadata` | Extract Metadata previews and saves database or object DDL. Search in Metadata finds names, comments and definitions and reveals the matching object in Explorer. |
| `TableData` | A document showing a table's rows: paging, server-side sort and filter (including "Filter by this value"), inline editing, in-grid find (`Ctrl+F` / `F3`), live selection aggregates (`SelectionAggregates` via `StatusCursorText`), and foreign-key navigation (`ForeignKeyNavigation`: jump to referenced parent rows via `F12`/context menu and open referencing child rows) |
| `ObjectEditor` | A document per database object: a form (and PSQL `SqlTextEditor` via `PsqlBodyBinding` for procedures and triggers), the DDL it will run, Apply and Revert |
| `BlobEditor` | The value viewer/editor dialog: text, image preview, hex dump, load/save files |
| `SqlEditor` | SQL editor tabs: `SqlLexer` (Firebird SQL tokens), `SqlScript` (statements, as isql splits them, SET TERM included, plus `FindStartFromCaret`), `SqlSymbolResolver` (`F12`/`Ctrl+Click` Go to Definition and `Shift+F12` Find Usages across SQL and PSQL editors), `SqlTextEditor` (AvalonEdit with highlighting, bracket matching, indent guides, Ctrl+/, anchored `ScriptGutterMargin` marks and runtime failure `F8`/`Shift+F8` navigation), `SqlFormatter` (Format, Ctrl+Shift+F: lays out a statement from its tokens, keeps the text between statements, and refuses if the result would not lex to the same tokens), zoom per tab from the Preferences font size (Ctrl+wheel, Ctrl+Plus / Minus / 0), Run (`Ctrl+Enter`/`F9`), Run Script (`F5`), Run from Caret (`Shift+F5`), Continue (`Ctrl+F5`), Stop (`Ctrl+Break`), per-tab script options flyout (`ScriptOptionChoices`), `Results 1…N` tabs (`ScriptResultTab`) & virtualized `Log` tab (`ScriptLogRow`), Pause/Edit/Retry banner, completion (`SqlCompletion` from `SchemaCache`), and routine parameter info (`SqlParameterInfo` in `InsightWindow`) |
| `Scripts` | UI-free `ScriptReader`, `ScriptAnalyzer`, `ScriptRunner`, `ScriptSummaryFormatter`, `ScriptLogExport`, isql command parsing and database location handling; adapters `IScriptConnection` / `IScriptHost`; session-backed runs for files and editor-backed runs for the SQL editor |
| `QueryBuilder` | Query builder tabs (New Query Builder, Ctrl+Shift+N; Open in Query Builder on a table or view): `QueryModel` (tables on the canvas with unique aliases, joins added along foreign keys when a table comes in, output rows with aggregates, sort and criteria), `QuerySql` (the SELECT it makes: FROM follows the joins from the first table, CROSS JOIN for a table joined to none, GROUP BY and HAVING from the aggregates, laid out by `SqlFormatter`), `QueryCanvas` (fixed card geometry, so join ends and hit tests follow from positions alone), `JoinLayer` (draws the joins), and the view: cards moved by their header, a column dragged onto another joins them, tables dropped from the builder's list or the explorer (`DatabaseObjectDrag`, in-process). Run and Open in SQL Editor hand the SQL to a new SQL tab (`SqlRequested`), which runs it with its own grid |
| `SchemaCompare` | Database schema comparer document (File > Compare Schemas, Explorer database menu): `DatabaseSchemaLoader` loads user metadata snapshots from two open databases; `SchemaObjectDdl` renders canonical Firebird DDL; `SchemaComparer` diffs all 11 object types with `INTEG_*` matching, options, and engine compatibility warnings; `SyncScriptGenerator` emits a 10-phase dependency-ordered sync script (`SET TERM`, stubs, `RECREATE PACKAGE BODY`, blocking FK drop/re-add) for copy, save, or opening in a SQL editor |
| `TableDataCompare` | Read-only row comparison (File > Compare Table Data or the Explorer table menu). `TableComparison` matches persistent user tables by shared primary-key columns or selected key columns and compares compatible stored columns by exact identifier. It scans through `IDatabaseSession.BeginReadOnlySnapshotAsync` and the existing query cursor on a dedicated attachment per selected connection. Two tables on one connection share a Firebird snapshot. `TableDataCompareViewModel` shows left-only, right-only, changed and equal counts, side-by-side values, and omitted columns. The scan stops with an error at 100,000 rows per side or a 128 MiB comparison-data budget. |
| `DatabaseDocumentation` | Schema reference document (File > Generate Database Documentation or the Explorer database menu). `DatabaseDocumentationReport` loads the same catalog metadata as `SchemaCompare` through a dedicated attachment and renders standalone HTML with linked tables and print styles. The preview loads the generated HTML from a private temporary directory and creates PDF from the same page. |
| `DatabaseDesigner` | ER diagram from the schema outline. `SchemaDiagram` lays out groups of related tables and keeps ordered column mappings. `DiagramSurface` draws selectable links under movable cards. The inspector connects to the existing table editor and applies foreign-key changes in a transaction. |
| `Security` | Users, roles and permissions document. `SecurityCatalog` reads Firebird account and database grant catalogs and follows role memberships and PUBLIC. `SecuritySql` composes quoted DDL for account, role and permission changes. |
| `Maintenance` | Database maintenance through the bundled Firebird utilities, secondary-file metadata through the session, and local Windows instance discovery and service controls. |
| `DatabaseProperties` | A read-only document with a database's engine, ODS, size, state and transaction markers |
| `Output` | The log panel |
| `Dependencies` | A panel listing what the selected object uses and what uses it |
| `Preferences` | The Preferences dialog (the activity bar's gear, Ctrl+,): Appearance (with the startup choices), Editor (font, line numbers, wrapping, checking, completion, keyword case), Scripts, Debugger, Shortcuts (keymap presets, filterable command list, live key capture, conflict detection with atomic replace, clear/reset) and License pages (a page taller than the window scrolls, and the window can be resized); every change applies at once |
| `Debugger` | The stored procedure, function, package and trigger debugger (docs/plans/procedure-trigger-debugger.md). Routines are parsed (`Psql/`: `PsqlParser`, `PsqlExpressions`, `PsqlScopes`, statement table), rewritten into an instrumented, selectable `EXECUTE BLOCK` (`Instrumentation/PsqlInstrumenter`: live T1 sub-procedure clones for procedures and single-call functions, recorded T2 sub-functions writing compact events to `USER_TRANSACTION` context variables drained without touching `ROW_COUNT`, `SourceMap` mapping positions back to user text, `SideEffectScanner` finding dynamic SQL, non-transactional side effects and possible identity inserts, written tables, active DB/table triggers and legacy UDFs) and run through `IDatabaseSession.StartDebugRunAsync` on a dedicated attachment in a transaction that is never committed (with `Context` reading `MON$CONTEXT_VARIABLES` from a fresh read-only transaction). `DebugSession` manages the state machine, conditional/hit-count/logpoint breakpoints, live step counts, error-path T2 drains, and ring-buffer mode (live state only, with Step Back, the timeline slider and Set Value disabled while history is limited). `DebugTrace` stores checkpoints every 4,096 events for fast time travel (`StateAt`/`StateAtStep`), and `TraceComparison` detects divergence on re-runs. `DebuggerService` allows one session at a time. `TriggerFiringPlanner` orders active DML triggers for "Fire all triggers" (inserting a `"Row write (skipped in emulated firing)"` marker) and parses `INSERT`/`UPDATE`/`DELETE` statements into `OLD`/`NEW` rows using `RDB$DB_KEY` for `UPDATE` and skipping identity/sequence defaults on `INSERT`. `DebugErrorExplainer` explains common GDS timeout, privilege and NOWAIT lock-conflict codes. UI: `DebuggerViewModel`/`DebuggerView` (Variables + collapsible Context variables, Watch with past-step `" (data as of now)"` and remote run-ahead labels, Call stack with `(recorded)` tags, Breakpoints, Output, Results, timeline slider, Step back `Ctrl+Shift+F11`, Re-run to here, Set value, Show generated SQL, trace budget ring-buffer prompt, elapsed timer and idle auto-stop), `ExpressionEvaluator` (SQL expressions evaluated in the paused transaction with injection guards), `DebugLaunchDialog`, `BreakpointDialog`, `SetValueDialog`, `GeneratedSqlDialog`, `BreakpointStore` (`breakpoints.json`, per saved connection, upgrading legacy `int[]` arrays), `PsqlSourceDocumentViewModel`/`PsqlSourceView` (read-only viewer for standalone functions and packages), and `IDebuggableDocument` on `ProcedureEditorViewModel`, `TriggerEditorViewModel` (DML, database and DDL triggers) and `PsqlSourceDocumentViewModel`. Exit, disconnect and close confirm before later SQL-transaction/discard prompts without stopping the run if cancelled. Shortcuts: F5/Shift+F5 locally in routine editors and source viewers, F9, F10, F11, Shift+F11, Ctrl+Shift+F11, Ctrl+F10, Ctrl+Shift+F5, Ctrl+Alt+B |
| `History` | The Query History panel (`QueryHistoryViewModel`, Ctrl+Alt+H): search, this-database filter, insert into the active tab or open in a new one |
| `SavedQueries` | The Saved & Shared Queries Library (`SavedQueriesViewModel`, Ctrl+Alt+Q): card-based reusable SQL library (`SavedQueryStore` in `saved-queries.json`) with inline-editable titles/descriptions/tags/SQL, folder collections, parameter metadata (`ParameterPromptDialog`), `ReadOnly`/`Write`/`Destructive` classification (`SavedQueryClassifier`), an opt-in Firebird 3–5 `BuiltInStarterQueries` pack, Git/folder-backed `.sql` sync (`SharedQueryLibrary`, `SharedQueryFileCodec`, `SharedLibraryWatcher`) + `.json`/`.zip` bundles (`QueryBundleSerializer`), local-only usage/revisions (`SavedQueryLocalStateStore` in `saved-queries-local.json`), and concurrent read-only `MultiDbQueryResultViewModel` execution |
| `Launcher` | Unified animated startup/launcher window (`720 × 460`, 16 px corners, `WindowStyle="None"` + `AllowsTransparency`): 280 px brand column with flame logo, `"Welcome to"` + `"FireStudio"` in red-to-yellow gradient (`Brush.Flame`), version, and trial badge; right column with `New connection`, `Open .fdb file`, and up to 8 recent connections (production chip, arrow/Enter/Escape navigation). Skipped when a file argument is passed or when `"Reopen last session instead"` is enabled in Preferences |
| `Welcome` | `StartupWelcomeWindow` + `SetupWizardViewModel` (shown once on first startup — tracked by `AppSettings.HasSeenWelcomeWindow` — and re-launchable via `tools.setupWizard`; 5-step onboarding wizard starting with the bilingual developer note and language picker, with Skip and per-step Use default), `WelcomeView` (full start page opened via `View > Welcome` or the trial banner) and `EmptyWorkspaceView` (shown inside the empty document area when no tabs are open: `"Connect to a database"`, action buttons, recent connections dropdown, and a clickable red-to-yellow gradient trial banner) |

`SqlMultiCursor` adds separate caret ranges to the shared editable `SqlTextEditor`, covering SQL
and procedure/trigger bodies. Ctrl+Alt+click toggles a cursor, Ctrl+Alt+Up/Down adds one on an
adjacent line, Ctrl+Shift+M extends to the next occurrence, and Ctrl+Shift+L selects all exact
occurrences (matching identifier boundaries for names). Alt+drag retains AvalonEdit's rectangle
selection. Each multi-cursor edit uses one document undo group; an external document edit clears
the additional carets. The primary caret stays native, and SQL execution uses its statement while
the status bar reports the cursor count. Completion resumes when the editor returns to one caret.

Preferences applies the Show whitespace setting to all `SqlTextEditor` controls through the
`Editor.ShowWhitespace` appearance resource and AvalonEdit's space, tab and end-of-line options.
The `Editor.CodeLigatures` resource also updates code typography. `SqlTextEditor` assigns the
chosen typography to each text run and keeps neighboring operator tokens in the same run for shaping.
SQL tabs expose `StatusFileFormatText` to the shell, reporting the save encoding including a BOM
when present, plus the current document's detected line endings. The status changes on load, save
and text edits without changing the existing file format.

`GoToLineDialog` validates line numbers before moving the caret. `BookmarkMargin` shares
document-local text anchors across editor view recreation, draws bookmarks in the gutter, and
tracks their line numbers as text changes. SQL editors save the resulting line numbers in
`SqlTabState` and restore them with the tab. The editor context menu exposes line navigation,
bookmark toggling, forward/backward navigation and clearing bookmarks.

`SqlLineTools` handles duplication, movement, joining, sorting and case conversion as single
document edits and reports the resulting selection and bookmark locations to `SqlTextEditor`.
The commands work in editable SQL and PSQL, preserving the existing line delimiters during line
reordering and offering the most common operations as keyboard shortcuts.

### Licensing

Every installation gets a 14-day free trial (`LicensePolicy.TrialDays`) from the first time
FireStudio opens; after that it needs a license key. `Licensing/ILicenseService` is the boundary
between the UI and the Software Solutions licensing server:

- `Current` is where the user stands, a `LicenseStatus`: `Trial` or `TrialEnded` with the day the
  trial ends, `Valid` with holder and expiry, `Expired`, or `Unverified` (no valid signed lease
  yet: the first launch without a connection, or a lease that ran out while offline). `Changed`
  announces a new standing.
- `ActivateAsync(key)` answers a key. `Valid` or `Expired` becomes the standing; `Invalid`,
  `NetworkError` and `BackendUnavailable` answer that attempt only, so a mistyped key never hides
  the trial.
- `RefreshAsync()` checks in at startup (`App.xaml.cs`, in the background): it starts the trial on
  the first launch and renews or revokes the stored license. A network failure keeps the standing.

The welcome page shows the standing ("Free trial · 9 days left", "Free trial ended") and, until a
key is active, a panel with the trial reminder, where to buy a license and the key field, with the
in-progress, error and retry states. The days left are counted from the clock on each read, so a
page left open past midnight stays right. Preferences › License shows the same standing with a key
box (`LicensePageViewModel`), so a key can be entered before the trial ends.

`LicenseLock` decides what blocks the app: with a service that `EnforcesLicense` (only
`ServerLicenseService`), the states `TrialEnded`, `Expired` and `Unverified` lock it. `App.xaml.cs`
(`EnsureLicensed`) shows `LicenseGateWindow` modally before the launcher, and again over the open app
when `Changed` reports a locked standing (a revocation found by the check-in). The window has the key
box, "Check again" (a `RefreshAsync`, which also starts the trial on a first launch) and Exit, and
closes by itself when the standing becomes `Trial` or `Valid` (`LicenseGateViewModel.Unlocked`).
`Unverified` locks too, or blocking the server would give a free trial. The clock is read when the
standing is evaluated, not continuously, so a trial that ends mid-session locks at the next start.
`LocalLicenseService` (no server configured) never locks.

`App.xaml.cs` (`CreateLicenseService`) uses `ServerLicenseService` when the server address and public
key are configured in `LicensePolicy`. Only Debug builds accept `FIRESTUDIO_LICENSE_URL` and
`FIRESTUDIO_LICENSE_PUBLIC_KEY` overrides. If Windows cannot identify the machine, the configured
service stays locked through `UnverifiedLicenseService`. An unconfigured build uses `LocalLicenseService`.

- `ServerLicenseService`: the server is the authority. `POST /api/v1/trials` starts one trial per
  machine (`MachineIdentity`: a hash of the Windows `MachineGuid`), so reinstalling does not restart
  it, and `POST /api/v1/licenses/activate` answers a key. Both return a **lease** signed with Ed25519;
  `LeaseVerifier` (BouncyCastle) checks the signature against the embedded public key, that the lease
  is for this machine, and the dates against the clock. A lease lasts at most 30 days, so the app
  works offline until then; after that the standing is `Unverified` until it can check in. The first
  launch needs the internet. `license.json` is `{ "version": 2, "trialLease", "trialEndedAt",
  "licenseKey", "licenseLease", "licenseExpiresAt", "lastSeenAt" }`. A rollback of more than a day
  relative to the last observed clock locks the license. Only a verified lease can make the standing
  `Trial` or `Valid`, the unsigned dates can only say "ended". `HttpLicenseApi` is the HTTP client
  (`ILicenseApi`, faked in the tests). The protocol is in `server/README.md` of the website repo.
- `LocalLicenseService`: keeps the day the trial started in `%APPDATA%\FireStudio\license.json`
  (`{ "version": 1, "trialStartedOn": "2026-12-07" }`); it validates no keys and holds no secrets.
  It answers any key with `BackendUnavailable` and enforces nothing.

#### Example: the table data grid

A good tour of how the pieces fit:

- `TableQuery` builds the page's `SELECT … ROWS m TO n` (one row more than the page, to know
  whether another page exists). Sorting and filtering happen on the server, so they apply to all
  rows, not just the loaded ones.
- Rows are `TableRow` objects: the loaded values plus staged edits and new/deleted flags.
- `TableDataViewModel` keeps column layout by exact column name, and `TableDataView` applies it to
  WPF's column visibility, display order, widths and frozen prefix. The grid retains source column
  indices for editing, sorting and foreign-key navigation. In-grid find searches visible columns.
  `TableViewStateStore` persists layouts in `table-view-state.json` under the profile or portable
  data folder, keyed by server, port, database and table. The shell shares the store across normal,
  reopened and foreign-key table tabs. Remembering layouts is optional in Preferences and the
  Setup Wizard. Reset clears the saved layout and restores the schema's column order and auto sizing.
- `ValueFormatter` shows values in invariant, unambiguous text (`2026-09-23`, `1234.5`), and
  `ValueParser` turns typed text back into the column's type (empty text stays `''` for text
  columns and becomes `NULL` for non-text columns; `Ctrl+0` / "Set NULL" sets any editable cell
  to `NULL`, and `ValueColumn` preserves an unmodified `NULL` text cell when opened and closed).
- Edits are only staged. **Commit** builds `INSERT`/`UPDATE`/`DELETE` statements with `TableEdit`
  (rows targeted by their primary key, as loaded) and runs them in one `IDatabaseTransaction`:
  everything is saved or nothing is. Tables without a primary key, and views, stay read-only.
- Values that can't be typed into a cell (binary BLOBs, long text) open in the `BlobEditor`
  dialog (double-click, Ctrl+Enter or the context menu). On OK its value is staged like any
  cell edit. Values of 16 MB or more may have been cut off when loaded, so the editor keeps them
  read-only.

Table Data's **Export CSV** streams the full result of the applied filter and sort from a read-only
snapshot on a separate attachment. It exports committed values and leaves both the current page and
staged edits in place. In the SQL editor, **Export shown rows** saves the active result tab in its
displayed order with its current filter. Use **Load all** first if the cursor still has rows. Both
commands produce UTF-8 CSV using the script engine's field encoding and replace the destination
only after the export completes.

On a table, **Import CSV** matches the file's header to destination columns and inserts the records
in one transaction. Columns omitted from the header keep their Firebird defaults. The parser
preserves quoted text and line breaks and treats unquoted `NULL` as a database null. A failed
record or cancellation before commit rolls the import back. The grid reloads after commit.

#### Example: the object editors

Every object editor derives from `ObjectEditorViewModel`, which does the shared work:

- The form's properties call `FormChanged()`. The editor's `BuildStatements()` compares the form
  with what was loaded and returns only the statements that change something; `Script` shows
  them live under the form, and Apply is enabled only when there are some.
- **Apply** runs every statement in one `IDatabaseTransaction` (all or nothing). If Firebird
  rejects one, its message shows inline and the form keeps what was typed. After a commit the
  editor reloads the object and raises `Applied`; the shell then calls
  `ActiveConnection.NotifySchemaChanged`, which reloads the explorer folder
  (`ExplorerViewModel.ReloadFolderAsync`) so new objects appear, and empties the completion cache.
  **Revert** reloads.
- `ObjectEditors` says which object types have an editor and creates one. The explorer offers
  "Edit" on those objects (double-click on objects without data) and "New …" on their folders.
- **Drop** (editor button, explorer menu or Del) goes through the shell: it asks with
  `ObjectEditors.DropPrompt`, runs `ObjectEditors.DropAsync` in its own transaction, then closes
  the object's editor and data tabs and reloads the folder. When Firebird refuses (another object
  depends on it), the reason shows inline in the object's editor, opened if it was not.
- Some forms need choices from the database before a new object can be filled in (an index's
  tables); they override `PrepareNewAsync`.
- The table editor keeps a row object per column (`TableColumnRow`) and per constraint
  (`TableConstraintRow`: `CheckConstraintRow`, `UniqueConstraintRow`, `ForeignKeyRow`), each
  compared with what was loaded. The selected column's description, collation and position are
  edited under the list. Firebird cannot alter a constraint or an existing column's collation,
  so a changed constraint is dropped and added again, and collation is only editable on new
  columns. Statement order matters: constraint drops (foreign keys first), the old primary key,
  column drops, column changes and adds, `POSITION` moves, the new primary key, constraint
  adds, then `COMMENT ON` for the table and its columns.
- `ObjectEditorView` is the shared frame (header, actions, error line, form, DDL preview); it
  picks the form for the editor's type with a `DataTemplate` (`GeneratorForm`, …).
- `Ddl` holds the SQL helpers: quoting, string literals, `COMMENT ON`, and `StoredName`, which
  turns a typed name into the stored one the way SQL does (plain names in upper case, "quoted"
  names as typed).
- Documents tied to a database implement `Shell/IDatabaseDocument`, so the shell closes them when
  the connection goes away. Closing an editor with unapplied changes asks first.

#### Metadata extraction

- Explorer routes **Extract Metadata** to `ShellViewModel`. `IDatabaseSession.ExtractMetadataAsync`
  starts the bundled Firebird `isql -extract` through `FirebirdMetadata`. The utility opens its own
  attachment using the target's connection settings and suppresses database triggers. The password
  is passed through the child process environment. The login needs permission to suppress database
  triggers. FireStudio shows extraction errors in the preview and ends the child process on cancellation.
- A database export keeps Firebird's generated schema script, including its dialect, dependency
  order, grants, comments and routine terminators. For an object export, `MetadataScript` uses the SQL
  splitter and lexer to keep the selected definition and its associated statements. Objects it
  refers to are prerequisites. Firebird's constraint-owned indexes are exported with their table.
  Run the script against a destination database created for the schema.
- The read-only function viewer also uses this object extraction path for legacy UDF declarations.
  It shows the entry point and module from the catalog even if metadata extraction fails, and
  disables breakpoints because the implementation runs in the native library.
- The read-only preview can save the script as UTF-8. **Copy Object DDL** puts the complete object
  script on the clipboard, using the same text as Save As. Saving writes a temporary file beside
  the destination before replacing it. Closing the preview or disconnecting its database cancels
  the request and discards late results.
- Dropping an object through its editor or the Explorer offers **Copy DDL and Drop**. The shell
  loads the same object extraction and copies it through the dialog service before beginning the
  drop transaction. Extraction and clipboard errors leave the object intact. A disconnect cancels
  extraction, and simultaneous requests for the same object are prevented.

#### Metadata search

- Explorer routes **Search in Metadata** to `ShellViewModel`. `MetadataSearchViewModel` queries the
  active database on its checker attachment using the same login. Core's `search_metadata` reads the
  committed catalog in batches by object type. It binds a literal case-insensitive substring, returns
  short excerpts and indicates when more matches exist than the dialog's 500-row limit.
- Results carry the Explorer object's exact type and name. Related metadata, such as a column or
  parameter, also has a member name. **Reveal in Explorer** refreshes the matching folder and selects
  the object on the originating database. Closing the dialog, disconnecting, or changing the search
  text cancels pending work.

#### Database documentation

- The documentation tab presents the user schema with a contents list, defaults, computed and identity clauses,
  constraints, links to referenced tables and domains, comments, and object definition SQL. The
  report renders escaped catalog text in a self-contained HTML page with no external assets.
- The embedded preview and PDF export use the Microsoft Edge WebView2 Evergreen Runtime. FireStudio
  initializes it when a report is ready to preview. A missing runtime leaves HTML export available.
  [WebView2 runtime distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution).
- Refresh replaces the loaded schema. Disconnecting or closing cancels pending reads, discards
  cancelled output, and releases the preview. Both formats finish writing a temporary file before
  replacing the selected destination.

#### Database designer

Open **Database Designer** from the Explorer database menu or Tools. The document reads user tables, column types, primary keys and foreign-key mappings through `IDatabaseSession.GetSchemaOutlineAsync`. It groups connected tables, shows composite relationships as one selectable link, and routes self-references back to the same table. The table navigator and inspector remain usable with the keyboard. Positions last for the open document and survive a schema refresh. Use Fit diagram, the zoom controls or Ctrl+scroll to change scale. Drag a card by its handle or middle-drag the diagram to pan.

New table and Edit table open the existing table editor. Add foreign key maps the selected table's columns to a referenced primary key, previews the statement, and runs it in a transaction. Remove relationship drops a selected constraint after confirmation. Use the table editor for unique-key targets and advanced referential actions. Successful changes notify the shared schema cache and refresh the Explorer.

#### Administration

**Users, Roles & Permissions** is available from Tools or the Explorer database menu. The account list uses `SEC$USERS` with the connected account's visibility and preserves the user-management plugin when changing a user. Passwords enter through a password box and are excluded from previews, status messages and diagnostics. Account creation, activation, administrator flags and password changes go to the server's security database. The database privileges table identifies the grantee, object or column, grantor and delegation options for each SQL grant. The access diagram follows database roles and PUBLIC and labels default memberships. Firebird determines the privileges active in a particular login, including implicit owner and administrator rights. Role editing shows the owner, allows comments and engine-supported system privileges, and lists members for inspection. Revoking an inherited grant changes it at its displayed source.

**Database Maintenance** can open against an active database, a saved connection whose database is offline, or an empty workspace for a local restore. The tab stays open when the database disconnects. Backup and restore use `gbak` and report its output. Backup files live on the client and are moved into place only after a successful backup. The database host interprets restore destinations and secondary-file paths. `gfix` provides read-only validation, repair, shutdown and online operations. Local ODS 12 files use the bundled Firebird 3 `gfix` in its own runtime. Replacing a database, repairing it, shutting it down or adding a permanent secondary file requires type-to-confirm. To consolidate a multi-file database, back it up and restore it to a new single-file database. `fbsvcmgr` supplies server properties and the Firebird log when the Services Manager grants access.

**Firebird Instances** inventories local Windows registrations and services, shows installed versions and live service status, and requests service start or stop using the current Windows account's permissions. It can control Windows services registered with the Service Control Manager. Standalone registrations appear for inspection.

#### Active transactions

**Tools > Active Transactions** and the Explorer database menu open one read-only monitor per connection. The grid shows open transactions, both idle and active, ordered by start time. Firebird limits results to the current login's monitoring privileges. The monitor calculates age on the server and displays the start time in the Firebird session's time zone.

`ActiveTransactionsViewModel` opens a dedicated attachment and reads `MON$TRANSACTIONS` and `MON$ATTACHMENTS` through a new read-only snapshot for every refresh, excluding its own attachment. The tab refreshes on open and on demand. Opt-in polling runs every five seconds while the document is selected. Errors leave the last successful snapshot and its refresh time visible. Closing the tab, disconnecting, or exiting cancels pending work and releases the monitor's attachment.

#### SQL monitor

**Tools > SQL Monitor** and the Explorer database menu open one tab per connection with the statements other attachments are running. `MonitorViewModel` is the base shared with Active Transactions: it owns the dedicated attachment, the one-read-at-a-time refresh in a fresh read-only snapshot, the opt-in five-second polling while the tab is selected, and the cancel-and-release on close; each monitor only says what to read (`CaptureAsync`).

`SqlMonitorViewModel` reads `MON$STATEMENTS` joined to `MON$ATTACHMENTS`, excluding its own attachment, and keeps the last read so "Show idle statements" filters without reading again. Running and stalled statements show by default; the SQL text is cut to its first 8,000 characters. The selected statement stays selected across refreshes while it still exists. Start a capture in **Live events** to see statements that start and end between snapshots. This tab hosts the same trace view and model as the standalone Trace Viewer. Closing SQL Monitor cancels the snapshot refresh and its trace session.

#### Database statistics

**Tools > Database Statistics** and the Explorer database menu open one tab per connection. `DatabaseStatisticsViewModel` is a `MonitorViewModel`: its counters come from `MON$DATABASE` joined to the database-level rows of `MON$IO_STATS` and `MON$RECORD_STATS`, and are cumulative since the server first opened the database.

The physical report is `fbsvcmgr action_db_stats` (data pages, index pages and record versions) run by `FirebirdMaintenance.StatisticsAsync` through the Services Manager, so it works embedded and against a server; it is bundled and needs no `gstat.exe`. `GstatReport` turns its text into table and index rows and the raw text stays in the Report tab. It runs on demand, can be cancelled, and is stopped with the tab. `IStoppableDocument` is what the shell stops and awaits when a tab with background work closes.

#### Index statistics and usage

**Tools > Index Statistics** and the Explorer database menu open one tab per connection (`IndexStatisticsViewModel`, a normal document on the main session, not a monitor). It reads `RDB$INDICES` and `RDB$INDEX_SEGMENTS`, shows the stored selectivity (1 / distinct keys) and recomputes one index or all active ones with `SET STATISTICS INDEX` (names quoted with `Ddl.Quote`, one transaction, reread after commit).

Usage is evidence, never a verdict. "Check usage" reads the plan Firebird would use for a statement through the checker connection, and `IndexUsageEvidence` remembers the indexes in it per connection (compact `INDEX (...)` and `ORDER ...`, and detailed `Index "..."` forms). An index no plan has shown reads "No usage observed", not "unused".

#### Code analyzer

**Tools > Code Analyzer** and the Explorer database menu open `CodeAnalyzerViewModel`, one tab per connection. Three metadata queries identify inactive triggers (`RDB$TRIGGER_INACTIVE`), compiled code Firebird marks invalid (`RDB$VALID_BLR` 0 on triggers, procedures and functions) and standalone procedures, functions and views with no incoming `RDB$DEPENDENCIES` row (types 5, 15 and 1). An analyzer refresh omits the no-known-callers finding for a standalone routine when a live trace on that connection has captured a successful execution. FireStudio clears those observations when it detects routine or unspecified schema changes. Packaged routines and legacy UDFs are excluded. Open object (or double-click) opens the editor for the finding.

#### Trace viewer

**Tools > Trace Viewer** and the Explorer database menu open `TraceViewModel`, one tab per connection. Start reads the database's server-side path (`MON$DATABASE_NAME`), writes a temporary trace configuration limited to that file name (a `SIMILAR TO` pattern: a full match, so no anchor) with statement start and finish, plans from 0 ms and errors, and runs `fbsvcmgr action_trace_start` through `FirebirdMaintenance.TraceAsync`. The utility streams events until it is stopped; stopping kills the process, which ends the trace session on the server (checked with `action_trace_list`).

Output arrives line by line. A header line (`timestamp (pid:id) EVENT_NAME`) closes the event before it, and output that goes quiet for 300 ms shows the event read so far, which later lines update in place. Events are bounded to 2,000, filtered by text, and keep their raw text. Plan lines go to `IndexUsageEvidence`, so the index tab learns which indexes real statements used. The tab is an `IStoppableDocument`: closing it, disconnecting and quitting stop the utility and wait for it, and the configuration file is deleted. Trace content stays out of the application log.

The viewer needs `plugins\fbtrace.dll` (Firebird 5's, shipped by `eng/Firebird.props`). Local ODS 12.0 files, which the bundled Firebird 3.0 engine opens, produced no statement events with the Firebird 5 or the 3.0 plugin, so they cannot be traced; a connection already open when the trace starts can show only part of its first statement.

#### Example: the dependencies panel

- `DependenciesViewModel` is a bottom tool panel. The shell feeds it the explorer's selection
  (`FollowAsync`); while the panel is hidden it only remembers the object and reads it once shown,
  so browsing the tree costs nothing. "Show dependencies" in the explorer's object menu opens the
  panel on that object.
- Opening an entry (double-click or Enter) shows that object's dependencies and pushes the current
  one for **Back**. A new object from the explorer starts a new history.
- Each read is numbered; a slow one finishing after a newer one started is dropped, so the panel
  always shows the last object asked for. Disconnecting the database clears the panel.
- `DependencyRow.Describe` turns the core's kind, `via` and `parts` into the muted text after each
  name ("foreign key FK_ORDERS_COUNTRY (CODE)", "uses AMOUNT, ID").
- The rows use the same `ObjectIcon` style as the explorer (`Theming/Controls/ObjectIcons.xaml`).

### Theming

Every colour, font and shared size lives in `Theming/`, so the look can change in one place and
switch between light and dark at runtime:

| File | Holds |
| ---- | ----- |
| `design-tokens.json` | The single source of the look: each theme's seed colours and overrides, and the shared sizes. **Generated from it, do not edit by hand:** `Palettes/<Name>.xaml` and `Metrics.xaml` (`eng/generate-tokens.ps1`, which runs `src/FireStudio.DesignTokens`; see below) |
| `Palettes/<Name>.xaml` (one per `AppTheme`) | Brushes by role (values in [theme.md](theme.md#4-palettes)): `Brush.Surface.*`, `Brush.Border.*`, `Brush.Text.*`, `Brush.Accent*`, `Brush.Status.*`, `Brush.Grid.*`, `Brush.Row.*`, `Brush.Tooltip.*`, `Brush.Dock.*`, and `Theme.IsDark`. Every palette defines the same keys. |
| `Typography.xaml` | `Font.UI`, `Font.Display`, `Font.Code`, the type scale and weights. `AppearanceSettings` applies saved font choices to open views through these resources. |
| `Icons.xaml`, `Icon.cs` | Lucide icons as `Geometry` resources (`Icon.Database`, `Icon.ChevronRight`, …), generated by `eng/generate-icons.ps1` from `third_party/lucide/icons`, and the `Icon` element that draws one: `<theming:Icon Glyph="{DynamicResource Icon.Database}" />` (16 px, 1.5 px stroke, colour from the inherited `Foreground`) |
| `Metrics.xaml`, `Metrics.Compact.xaml` | Generated radii, heights and spacing shared by control styles and views (`Space` values are doubles; `Gap` and `Inset` values are WPF thicknesses). `Metrics.Compact.xaml` overrides `Height.Control` (28), `Height.ControlLarge` (28), `Height.GridRow` (24), `Height.TreeItem` (22), `Height.Tab` (30), `Padding.Button` (12,0), and `Inset.Island` (12,8) when `AppearanceSettings.ApplyDensity` switches to Compact density |
| `ThemePalettes.cs`, `AppThemes.cs`, `ThemeSwatch.cs` | `ThemePalettes` loads a theme's palette file and tells which theme a palette is; `AppThemes.IsDark` says what kind a theme is without loading it; `ThemeSwatch` draws a miniature window from one theme's own palette (the Preferences picker's tiles) |
| `Motion.xaml`, `MotionTokens.cs`, `CubicBezierEase.cs` | The motion tokens of [theme.md](theme.md#12-motion): `Motion.Micro` (90 ms), `Motion.Short` (150), `Motion.Medium` (200), `Motion.Long` (250), `Motion.Dialog` (220), `Motion.ActivityPass` (1400), `Motion.Shimmer`, `Motion.Glow`, and `Easing.Standard`, `Easing.EmphasizedDecelerate`, `Easing.EmphasizedAccelerate`, and `Easing.Exit` (alias). `MotionTokens` holds the values; `Motion.xaml` exposes them to XAML |
| `ActivityLine.cs`, `Controls/ActivityLine.xaml` | Top-edge 2 px flame activity line (`ActivityLine` control and `Activity.IsRunning` attached property via `TopEdgeAdorner`), hidden from UI Automation and snapping to a static bar under reduced motion |
| `MotionSettings.cs`, `MotionVisualStateManager.cs`, `Motion.cs` | Reduced motion and the transitions: `MotionSettings.Current` combines the user's motion level (None, Low, Medium, High; see `MotionLevel.cs` and `Motion.Effects.cs`) with Windows' animation setting live, `Plays(MotionTier)` gates each animation and `IsEnabled` is true above None; `MotionVisualStateManager` drops visual state transitions while it is off; `Motion.DialogEntrance` (set by `Window.Dialog`) scales a dialog's content 0.97 → 1 and fades it in, and `Motion.RiseIn` is a page entrance |
| `DialogChrome.cs` | What a dialog's own title bar (`Window.Dialog`) needs from code: its close button's command, and a re-measure for dialogs that size to their content |
| `RoundedClip.cs` | `RoundedClip.IsEnabled`, an attached property for a `Border`: clips its child to the border's rounded inner edge (corner radius minus the frame), following resizes. `Border.Pane` sets it |
| `Placeholder.cs` | `Placeholder.Text`, an attached property that shows grey hint text in an empty `TextBox` or `PasswordBox` (drawn by the input template) |
| `Controls/*.xaml` | Control templates and base styles: `Base.xaml` (`Window.Base`, `Window.Dialog`, `Focus.Ring`, text styles `Text.Title`, `Text.Muted`, `Text.Caption`, `Text.Error`, …), `Buttons.xaml` (`Button.Primary`, `Button.PrimaryLarge`, `Button.SecondaryLarge`, `Button.Ghost`, `Button.Card`, `Button.Danger`, `Button.Link`), `Base.xaml` also holds `Border.Pane` (a framed card for a secondary area of a document) and `GridSplitter.Pane` (the splitter above or beside one, with an always-visible handle), `Inputs.xaml` (with `TextBox.CodeInPane`, code in a pane without a field of its own), `Choices.xaml` (`CheckBox.Toggle`), `SqlEditor.xaml` (the SQL editor's colours from `Brush.Syntax.*` and `Brush.Editor.*`, and its search panel), … |
| `ThemeService.cs` | `IThemeService`: swaps the palette dictionary in the application resources |
| `DockTheme.cs`, `Docking.xaml` | AvalonDock's theme: the VS2013 theme with our island templates for docked panes on top (`Dock.DocumentPane`, `Dock.ToolPane`, document tab and tool window header styles) and custom FireStudio chrome for floating document and tool windows (`LayoutDocumentFloatingWindowControl`, `LayoutAnchorableFloatingWindowControl`, 36 px title bar, Windows-style caption buttons, and canvas inset; adapted from AvalonDock, Ms-PL, see `third_party/avalondock`), its brushes taken from the palette |

Rules:

- **Views use tokens, never literals.** Colours, font families, font sizes and weights come from
  these keys through `DynamicResource` (`Foreground="{DynamicResource Brush.Text.Muted}"`,
  `Style="{DynamicResource Text.Error}"`). `DynamicResource` is what lets a palette swap restyle
  open windows. Code does the same with `new DynamicResourceExtension("Brush.Text.Muted")`.
- **Layout stays in the view.** Margins and sizes that only place things on one screen are fine as
  literals; anything that defines how a kind of control looks everywhere goes in `Theming/`.
- **View styles extend the base style.** A view's own style for a control must say
  `BasedOn="{StaticResource {x:Type Button}}"`, or it hides the theme's style for that control.
- **Windows set `Style="{DynamicResource Window.Base}"`**, because implicit styles do not apply to
  `Window` subclasses; it also gives them the app icon (`Assets/FireStudio.ico`, which the exe
  carries too, as its `ApplicationIcon`). Dialogs set `Window.Dialog`, which adds the entrance and
  draws their title bar from the palette (a rule test requires it of every window but the main
  one): `WindowChrome` removes Windows' light bar, the template draws the title and a close button,
  and `DialogChrome` (set by the style) handles the close command and measures a self-sizing
  dialog again once its window exists, because WPF sizes it with the standard bar first.
- **Motion goes through visual states.** A template that animates a state change puts a
  `MotionVisualStateManager` on its root and describes the change as visual states (the control's
  own groups: `CheckStates`, `SelectionStates`, `FocusStates`, …) with a `Storyboard` on each
  `VisualTransition`, using `Motion.*` and `Easing.*`. The control then shows its first state
  without a transition, animates later changes, and snaps while reduced motion is on. Animate
  `Opacity` and transforms, never brush colours, so a palette swap stays instant. Code-behind
  transitions check `MotionSettings.Current.IsEnabled` first.
- **AvalonDock is the exception:** it reads colours from its theme object, so `MainWindow` sets
  `DockingManager.Theme` from `IThemeService.DockTheme` and replaces it on `Changed`.
  `DockTheme.BrushMap` lists which VS2013 brushes follow the palette.

**The token pipeline.** `design-tokens.json` supplies the built-in palettes. The
`FireStudio.Palettes` library derives the whole key set from seven seeds and implements the contrast
and distinctness checks in [theme.md](theme.md#4-palettes). The `FireStudio.DesignTokens` console tool
uses the library to generate the committed palette and metrics XAML. A new built-in theme is a JSON
entry, an `AppTheme` value, an `AppThemes.IsDark` case and a display string (`Preferences_Theme<Name>`);
`DesignTokensTests` ties the enum, the JSON, the files and the strings together. The app never
tests a theme's name for its look: `DockTheme` picks AvalonDock's dark or light base from the
palette's `Theme.IsDark`, and `ThemeService` finds the current theme from the palette file it has loaded.
The collection now includes Porcelain, Sandstone, Sage and Rosewater. Their seven collection seed colours
are retained; theme-specific overrides tune muted text, syntax comments, accent foregrounds and surfaces
where needed to meet `ContrastRules`.

**The picker.** Preferences > Appearance shows `ThemeChoice.All` as a `ListBox` of tiles
(`ListBox.ThemeTiles`), grouped Dark and Light; each tile is a `ThemeSwatch`. The arrow keys move the
selection, and a choice is saved and applied at once. The list has no ScrollViewer of its own (its
template is a border around the items): the page scrolls, and a ScrollViewer inside a scrolling page
swallows the mouse wheel over it (known-bugs #11). Keep that in mind for any list or editor placed inside
a page that scrolls.

Preferences > Appearance opens `CustomThemeDialog`, a resizable visual editor with a hue/saturation
wheel (`ColorWheel`), channel sliders, HEX/RGB fields, a clickable application sample and a real
read-only `SqlTextEditor` showing sample SQL. `CustomThemeViewModel` owns the draft, original,
undo history and validation. The seven seed colours and optional nine syntax overrides use
`PaletteDeriver` and `ContrastRules`. Any built-in can be a starter; its hand-tuned overrides are
retained for tokens whose seed-derived value has not changed. The samples receive their palette
in a local resource dictionary, so they can preview even contrast failures and remain independent
of the live app theme. Temporary application-wide preview uses `IThemeService` with a debounced
valid draft and restores the previous applied palette on cancel, close or toggle-off. Apply saves
the custom palette (including its optional starter and syntax overrides) and activation flag in
`settings.json`. Earlier seven-seed settings still load. `ThemeService` restyles AvalonDock from
these resources and falls back to the chosen built-in palette if saved custom colours fail validation.

When **Follow Windows theme** (`AppSettings.FollowWindowsTheme`) is enabled, `WindowsThemeMonitor`
reads Windows' `AppsUseLightTheme` registry value and listens to `SystemEvents.UserPreferenceChanged`,
dispatching palette updates to the UI thread through `AppearanceSettings.ApplyPalette` to switch
between `Forge` (dark) and `Ignition` (light) without overwriting the saved manual or custom theme.

The theme is chosen in Preferences. To see another one for a single session without saving it, set
`FIRESTUDIO_THEME=Merlot` (or `Linen`, or any `AppTheme` name) in the environment that starts it.

`ControlGalleryTests` renders `tests/FireStudio.App.Tests/Theming/ControlGallery.xaml` (every
standard control in its common states), an open context menu and a tooltip in each palette, and
writes the images to `gallery/` next to the test binaries. Use them to review a template change in
every theme; a template that throws or has a broken binding fails the test.

`ThemeRulesTests` enforce these rules by reading the source files: a colour or font literal, an
unknown resource key, a view style without `BasedOn`, a window without `Window.Dialog`, a
`GridSplitter` without `GridSplitter.Pane`, a palette that is not generated or defines other keys
than the rest, or a thin mark drawn in `Brush.Accent` instead of `Brush.Accent.Indicator` fails the
build's tests with its file and line. The tests scope pill radii to buttons, chips and segmented
controls. `PaletteContrastTests` check every palette's contrast, distinctness and
tone separation (the islands a step lighter than the canvas; hover, separators, inputs and menus visible), and
`DesignTokensTests` check that the committed XAML is what the JSON generates.

### Strings and localization

All UI text is in `Resources/Strings.resx`, used from XAML as `{x:Static res:Strings.Name}` and
from code as `Strings.Name`. Keys are prefixed by area (`Command_`, `Connect_`, `TableData_`, …).
Formats take `{0}` placeholders and are applied with `CultureInfo.CurrentCulture`. No text should
be hard-coded in XAML or C#.

`Strings.resx` is the English (neutral) text and `Strings.es.resx` the Spanish one; the build turns the latter
into a satellite assembly and `ResourceManager` picks it by culture. The language is a setting
(`AppSettings.Language`, `AppLanguage`, Preferences > Language). `AppLocalization.Apply` sets the thread cultures
and `Strings.Culture` at startup (`App.xaml.cs`) and again when the setting changes, so numbers and dates follow the
language too. Windows already open keep the text they were built with; Preferences says to restart for a full
switch. To add a string: add the key to both files with the same `{0}` placeholders (`LocalizationTests` fail on a
missing key, a different placeholder, an empty Spanish text or a key no code uses). A key built at run time, like
`GetString($"Preferences_Theme{theme}")`, counts as used through its prefix. To add a language: a new
`Strings.<culture>.resx` and an `AppLanguage` value.

## Cross-cutting concerns

### Threading

- The UI thread only runs view models and views.
- Database work runs on the thread pool: `IDatabaseSession`/`IDatabaseTransaction` methods are
  `async` and use `Task.Run` around the synchronous bridge calls.
- View models `await` those calls, so they resume on the UI thread and may touch bound
  collections directly.
- The core serializes calls on the same connection, so two panes using one database at once
  are safe (they simply take turns). The SQL editors use their own connection
  (`EditorConnection`), so their statements do not make the other panes wait.

### Errors

```
firestudio::core::Error ──(bridge)──▶ CoreException ──▶ caught by the view model ──▶ shown inline
                                                  └─ or not caught ──▶ ErrorHandler ──▶ logged + message box
```

- Expected failures (a bad filter, a rejected commit, a wrong password) are `CoreException`s. View
  models catch them and show `ex.Message` where the user is looking, e.g. above the grid.
- Anything else is a bug. `ErrorHandler` logs it with its stack trace and tells the user where
  the log file is. UI-thread errors keep the app running; a crashed background thread is logged
  before the process goes down.

### Logging

```
core log() ──▶ CoreRuntime handler ──▶ CoreLogForwarder ──▶ ILogger ──┬─▶ Serilog file (%LOCALAPPDATA%\FireStudio\logs\firestudio-YYYYMMDD.log, 14 days)
app ILogger<T> ───────────────────────────────────────────────────────┘─▶ Output panel (OutputPanelLoggerProvider)
```

Core and app messages end up in the same log file and Output panel. Debug builds log at Debug
level, release builds at Information.

When `FireStudio.portable` sits beside the executable, `AppDataFolder` selects `FireStudioData`
beside it. Startup checks that this directory is writable before opening any stores, skips the
legacy profile migration, and sends logs to `FireStudioData/logs`. Credential encryption and license
verification keep their usual Windows user and machine bindings.

## Build and runtime files

- `eng/FireStudio.Cpp.props`: shared C++ settings (C++20, warnings as errors).
- `eng/Firebird.props` / `Firebird.targets`: the first build downloads the official Firebird kits
  (versions pinned, SHA-256 checked), one target run per `@(FirebirdKit)`:
  - **Firebird 5** into `third_party/firebird/<version>/`. Its headers compile the core, and its client
    plus the **embedded engine** (`plugins/engine13.dll`, ICU 63, `intl/`, `tzdata/`, …) are copied next
    to `FireStudio.exe`, so local `.fdb` files open without a server. The build also copies `isql.exe`
    from this kit and adds a UTF-8 process manifest so the extractor receives Unicode arguments.
  - **Firebird 3.0** into `third_party/firebird-engine12/<version>/`, outside `third_party/firebird` so the
    scripts that pick the kit there never choose it. Only its engine is shipped: `plugins/engine12.dll`,
    with `plugins/msvcr100.dll` beside it (Firebird loads plugins with their own folder as the search
    path), and ICU 52 with `msvcp100.dll` in the root folder. Engine12 runs on Firebird 5's `fbclient`
    (it imports it by ordinal, and those have not changed since 3.0) and Firebird 5's `intl/`.
- `eng/firebird.conf`: FireStudio's own Firebird configuration, shipped instead of the kit's. It sets
  `Providers = Remote, Engine13, Engine12, Loopback` and `ServerMode = SuperClassic`. The shared mode
  lets FireStudio and the extractor open the same embedded database concurrently, using the same
  Firebird lock directory. Each attachment has its own page cache. Remote connections use the mode
  configured on their server.

### Embedded engines

Local connections (no host) pass `Providers=Engine13,Engine12` in the attach parameters
(`connection.cpp`), which take precedence over `firebird.conf`, so a Firebird server on the same
machine is never tried. Firebird tries the providers in order:

- **Engine13** (Firebird 5) opens ODS 13.0 and 13.1, and creates every new database (ODS 13.1).
- **Engine12** (Firebird 3.0) is reached only when Engine13 turns a file down because of its on-disk
  structure. It opens ODS 12.0 databases as they are, with the ICU 52 collations they were built with.
  Engine13 keeps using ICU 63.
- When neither engine can open a file, Firebird's error reaches the user unchanged.

`Connection::info()` tells which engine has a database open: `server_version` names Firebird 3.0 or 5.0.
- `eng/build.cmd`: finds Visual Studio and builds the solution from any shell.
- `eng/run-tests.ps1`: runs both test suites against an existing build.
- `eng/start-test-server.ps1`: starts a Firebird server from the kit for network tests.
- `eng/test-remote-monitoring.ps1`: runs the physical statistics and trace permission checks against
  disposable loopback-only Firebird 3 and 5 servers. It copies each kit into a temporary directory
  and removes the server and its data when the test ends.
- `.github/workflows/build.yml`: CI builds Debug and Release, starts a test server, runs every
  test and uploads the Release app as an artifact.

### Packaging

For website updates, pass `-SigningKeyPath` to `eng/package-installer.ps1` or set
`FIRESTUDIO_UPDATE_PRIVATE_KEY` to the path of a dedicated 32-byte Ed25519 seed file (raw or
base64). Keep it outside the repository and reuse it across releases. Packaging installs only
the public key as `FireStudio.update.pub` next to the executable and signs the version, URL,
SHA-256 and optional notes in `latest.json`. The app rejects unsigned updates and updates
signed by a different key. Builds without a verification key cannot auto-update. Store builds
use Store updates independently.

Two ways out, from the same staged build: the Inno Setup installer (`eng\package-installer.ps1`) and the Microsoft
Store package (`eng\package-msix.ps1`, manifest in `eng\msix`). The C++/CLI bridge cannot be published
self-contained (NETSDK1121), so the installer installs the .NET 10 Desktop Runtime when it is missing. A package
cannot install prerequisites, so the MSIX carries the runtime itself: `hostfxr.dll` next to `FireStudio.exe` plus
`shared\Microsoft.NETCore.App` and `shared\Microsoft.WindowsDesktop.App` make the app host use them, and the
Visual C++ runtime sits next to the exe in both. The runtime inside the package is not updated by Windows Update:
rebuild the package after each .NET patch. We do not sign the package: Partner Center gives its identity
(name, publisher) and the Store signs what it publishes (`-TestSign` makes a self-signed one for local tries).
It is x64, `Windows.Desktop`, with `runFullTrust`. The app icon and the PNGs in
`logos/MicrosoftStore/Package` share the same source artwork. Packaging copies the scale and
target-size variants into the MSIX, including light and dark unplated taskbar icons. The 300 px
listing tile is ready for Partner Center. `makepri.exe` builds `resources.pri` for the manifest
images, and packaging verifies each unplated target-size candidate in the index before calling
`makeappx.exe`. [Logo files and generator](branding.md)

`AppPackage.IsPackaged` (`GetCurrentPackageFullName`) tells the two apart. A packaged app skips the startup update
check and hides that setting (`App.xaml.cs`, Preferences): the Store updates it, and its rules do not allow an app to
download and run its own installer. First published on the Store on 2026-12-17 as package 0.9.1.0, built before the version moved to 1.0.0; the next submission is 1.0.0.0 (the package version is the app's `<Version>` as major.minor.build.0, and the Store only accepts a higher one).

## Testing

| Suite | Tests | How |
| ----- | ----- | --- |
| `tests/FireStudio.Core.Tests` (doctest) | the core on its own | Real databases created in the temp folder through the embedded engines, and copies of the Firebird 3.0 and 4.0 databases in `tests/fixtures`; network tests when `FIRESTUDIO_TEST_SERVER` is set |
| `tests/FireStudio.App.Tests` (xUnit v3) | view models, commands, stores, the bridge end to end, script engine, and WPF views | `Support/Fakes.cs` supplies database and dialog fakes. Script tests also use real embedded Engine13 and Engine12 databases. `Support/Sta` serializes view tests that load shared WPF resources. `Support/WpfTracing` initializes binding tracing once so tests can exercise concurrent tracing for bindings built in code. |

Tests that use the native runtime share the `CoreRuntimeTests` xUnit collection so they never run
in parallel with each other. Tests that switch reduced motion on or off
(`MotionSettings.Current.OverrideForTest`) share the `MotionSettings` collection, because the
setting is process-wide. `TemplateMotionTests` show each animated template in a window and check
that its first state appears without a transition, that later changes transition (the visual
state group reports the change only when the transition ends), and that reduced motion snaps.

Both suites run on the Firebird files exactly as FireStudio ships them: the app tests get them next to
their executable like `FireStudio.exe`, and the core tests' build copies them into `x64/<Configuration>/firebird/`
(`FIRESTUDIO_FIREBIRD_ROOT`). The test databases in `tests/fixtures` (`fb3-ods12.fdb`, `fb4-ods13.fdb`) come
from `eng/make-test-databases.ps1`, which builds them from `tests/fixtures/sample.sql` with the official
Firebird 3.0 and 4.0 kits, because Firebird 5 cannot create older on-disk structures. Run it by hand only to
change them. They are copied next to the tests (`FIRESTUDIO_TEST_FIXTURES` for the core tests), and tests
always open a temporary copy.
