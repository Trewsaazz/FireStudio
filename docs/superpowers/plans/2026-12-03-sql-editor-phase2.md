# SQL editor: transactions, tabs that follow you, and checking as you type

## Context

Phase 2 of the roadmap has three SQL-editor items left before its bigger tools:

1. Transaction control: Commit/Rollback, a pending-transaction indicator, isolation level, an auto-commit toggle, and a "Production" confirmation before Commit.
2. A connection picker, tabs and unsaved drafts restored on restart, and query history.
3. Syntax check as you type, a SQL formatter, and editor font size and zoom in Preferences.

The user wants all three built to a high standard, with the syntax check planned most carefully.

What exists today:
- Every statement runs in its own transaction, committed on success. All SQL tabs on a database share one editor connection (`EditorConnection`, one statement at a time through a gate).
- The core `Transaction` has a fixed read-committed TPB, no cancel, and no cursor.
- Nothing persists except saved and recent connections (`JsonListFile<T>` in `%APPDATA%\FireStudio`). There is no settings store, Preferences window, session restore, history, prepare-only API, formatter, or zoom.
- Firebird errors reach the app as text only; Run finds the position with a regex.

Decided with the user:
- **Transactions are per tab.** Each tab gets its own Firebird transaction on the shared editor attachment, so no extra connections.
- **Build a minimal Production flag now:** a checkbox on saved connections, a warning chip, and a confirmation before Commit. Connection colours stay in the design-system item.
- **The syntax check gets its own connection** per database, opened only while a SQL editor on that database is open.
- **Quit keeps SQL drafts silently** and restores them. Quit still asks about uncommitted transactions and unapplied table/object edits.

Process, as before:
- Three branches, one per roadmap item, in roadmap order.
- Each branch gets a short spec and plan in `docs/superpowers/`, TDD with RED watched before GREEN, and one commit per layer.
- No AI co-author.
- Merge `--no-ff` after Debug and Release builds and all tests pass locally; push, then delete the branch.
- No per-branch reviewer. One whole review runs at the end of Phase 2 (user preference).

---

## Branch 1 — `feature/sql-transactions`

### Core (`connection.h/.cpp`, `firebird/statement.cpp`)
- `TransactionOptions { Isolation isolation = ReadCommitted; bool read_only = false; }`, where `Isolation` is `ReadCommitted | Snapshot | SnapshotTableStability`.
  - Build the TPB from it. Today's hard-coded TPB becomes the default; `firebird::Transaction` gains an options constructor.
  - `begin_transaction(const TransactionOptions& = {})`.
- `Transaction::open_query(sql, params, options, stop)` returns the existing `QueryCursor`, running in the user's transaction.
  - It never commits; `close()` only closes the cursor.
  - Generalize `QueryCursor::Impl` with an `owns_transaction` flag.
- `Transaction::execute(..., stop)` runs inside the `cancellable` window, so Stop works.
- A failed or cancelled statement leaves the transaction open. Firebird undoes just that statement through its implicit savepoint; a test proves the earlier statements' work survives.
- `commit()`/`rollback()` first close that transaction's open cursors.
- `Connection` tracks its open `Transaction`s like cursors. `close()` rolls them back before detaching, and a later call throws `InvalidArgument`.
- Tests (`transaction_tests.cpp` + `cursor_tests.cpp`):
  - each isolation level, checked by observable behaviour: snapshot doesn't see another connection's commit; read committed does
  - read-only rejects writes
  - a cursor inside a transaction sees uncommitted rows
  - commit closes cursors
  - a cancelled statement keeps the transaction and earlier rows
  - close with an open transaction rolls back

### Bridge
- `DatabaseConnection.BeginTransaction(TransactionSettings)`.
- `DatabaseTransaction.Execute(..., CancellationToken)` and `OpenQuery(...)`, reusing `StopRelay` and `QueryCursor`.

### App
- `IDatabaseSession.BeginTransactionAsync(TransactionSettings, ct)`.
- `IDatabaseTransaction.OpenQueryAsync` and a cancellable `ExecuteAsync`, using the existing `Cancellable` helper in `FirebirdConnector`.
- `EditorConnection.BeginTransactionAsync` hands out an `EditorTransaction`. Its statements, fetches, commit and rollback go through the same gate.
- `EditorConnection.Dispose` rolls back open transactions, deferred like the session.
- Fakes: `FakeTransaction` gains cursors, `Pending`, and isolation recorded.

### SQL editor (`SqlEditorViewModel`, `SqlEditorView.xaml`)
- **Toolbar after Run/Stop:**
  - an **Auto-commit** toggle, on by default
  - an **Isolation** dropdown (Read committed / Snapshot / Snapshot table stability), disabled while a transaction is open
  - **Commit** and **Rollback** buttons, enabled while a transaction is open
  - an amber **"Transaction open · 3 statements"** chip per theme.md ("open transaction = amber chip")
  - Shortcuts: Ctrl+Alt+Enter commits and Ctrl+Alt+Backspace rolls back.
- **Auto-commit off:** the first Run starts the tab's transaction with the chosen isolation, and later Runs, Load more and Load all use it.
  - Statements that fail stay in the transaction; the chip shows the count of statements that ran.
  - Commit or Rollback ends the transaction, closes an open result's query (Load more disappears), and puts the outcome and time in the summary.
- **`COMMIT` / `ROLLBACK` / `SET TRANSACTION` typed in the editor** are intercepted by their first keywords; they are never sent raw.
  - With auto-commit off they act like the buttons, or start the transaction with those options.
  - With it on, the summary says "Auto-commit is on: nothing to commit".
  - Today a raw `commit` would commit Firebird's own transaction behind our wrapper.
- **Asking before work is lost:**
  - Turning auto-commit on with a transaction open asks Commit / Rollback / Cancel.
  - So do closing the tab, disconnecting the database, and quitting.
  - `ShellViewModel.ConfirmExit` and `OnDocumentCloseRequested` gain a three-way dialog; `IDialogService` gets a `Choose(title, message, options)`.
- **Lost connection:** the transaction is gone. The chip clears and the summary says "The connection was lost; the transaction was rolled back."
- **Production flag:**
  - `SavedConnection.IsProduction` plus a checkbox in the Connect dialog, flowing to `ActiveConnection.IsProduction`.
  - The editor shows a warning chip "Production".
  - Commit, including a typed `COMMIT`, asks for confirmation with a Danger button filled on the final confirmation (theme.md). In auto-commit mode a data-changing statement on Production asks once per run: "Run and commit on Production?". This is my call, since auto-commit commits silently otherwise; I'll flag it in the summary.
- Tests:
  - VM tests for each path above with fakes
  - view test: toolbar in both themes, no binding errors
  - shell tests for the close, quit and disconnect prompts
  - store test for `IsProduction` round-trip, with old files loading as false

---

## Branch 2 — `feature/sql-editor-sessions`

### Connection picker
- The database name in the editor header (`SqlEditorView.xaml:34-37`) becomes a dropdown (existing ComboBox style). It lists `ExplorerViewModel.Databases`, saved plus open, with a connected dot.
- Picking a disconnected saved database connects through `ConnectionCoordinator.ConnectAsync`.
- Moving a tab updates `_target`, `_savedConnectionId`, `DatabaseName` and the title. These fields become mutable, with one `MoveTo(ActiveConnection)`.
- Disabled while running or while a transaction is open (tooltip says why). An open result's query is closed.

### Tabs and drafts restored
- **`SqlSessionStore`** (`JsonListFile<SqlTabState>` → `session.json`) saves, per tab:
  - the tab number and file path
  - the text, when it is untitled or differs from the file
  - the caret position
  - the database identity: `SavedConnectionId`, else host/port/database/user, never a password
  - auto-commit and isolation
  - which tab is active
- Saved 2 s after the last change (debounced) and on quit, so a crash loses at most seconds.
- **On startup** the shell recreates the tabs in order, disconnected; each attaches when its database connects (existing `OnConnectionAdded`/`IsTarget`). `_lastSqlEditorNumber` continues after the highest restored number.
- **A file-backed tab:** if the file changed on disk and the tab has no draft, reload it. If both changed, keep the draft and mark the tab changed.
- **Quit** no longer asks about SQL text: `ConfirmExit` drops `SqlEditorViewModel { HasChanges }` and keeps the transaction and table/object-edit checks. Closing a tab still asks.

### Query history
- **Recorded:** every statement run (Run, typed COMMIT, …), with its text, database name and identity, time, duration, and outcome (rows / affected / error / cancelled).
- **Stored** append-only as JSON lines in `history.jsonl`, capped at 5,000 entries and compacted at startup.
- **Passwords are redacted:** the literal after `PASSWORD` in `CREATE/ALTER USER` and `ROLE … PASSWORD`, found with the lexer, not a regex on raw text.
- **UI:** a **Query history** tool panel, docked like the others (the `Tools` anchorables):
  - a search box, a filter to "this database", newest first
  - double-click inserts into the active SQL tab at the caret
  - "Open in new tab"
  - Ctrl+Alt+H opens it.
- Tests:
  - store round-trip, damaged-file recovery and compaction cap
  - restore matching by saved id and by settings
  - draft vs. changed file
  - picker move and its disabled states
  - history recording, redaction and search
  - ConfirmExit no longer asking for SQL text

---

## Branch 3 — `feature/sql-check`

### Settings and Preferences (prerequisite)
- **`SettingsStore`** (`settings.json`, same atomic JSON pattern) plus an `AppSettings` record, created once and shared through DI.
  - Fields now: `Theme`, `EditorFontSize` (default 13, 8–32), `CheckSqlAsYouType` (true), `KeywordCase` (Upper / Lower / AsTyped, default Upper).
  - Changes raise an event.
- **Preferences window** (Tools › Preferences, Ctrl+,) with two pages:
  - **Appearance:** theme Merlot / Linen. `ThemeService` already swaps dictionaries at runtime; the `FIRESTUDIO_THEME` env var still overrides.
  - **Editor:** font size, check as you type, keyword case.
  - Ligatures, zebra rows, folded menu and Follow Windows stay in the design-system item.

### Font size and zoom
- The editor font size comes from settings: `ThemeService` overrides `FontSize.Code` in app resources, so every editor updates through the existing DynamicResource. `ThemeRulesTests` forbids literals.
- **Zoom:** Ctrl+wheel and Ctrl+Plus / Ctrl+Minus / Ctrl+0 in a SQL editor.
  - Zoom is per tab and not saved; it multiplies the Preferences size, clamped 8–48.
  - The results grid is left as is.

### Syntax check as you type
**Engine.**
- **Core: `Connection::check(sql) → std::optional<Problem>`.**
  - Starts a read-only read-committed transaction, calls `attachment->prepare`, then `statement->free()` and rollback. Prepare never runs anything.
  - `Problem` has `message`, `kind`, `line` and `column`. `kind` is Syntax (`isc_dsql_token_unk_err`, `isc_command_end_err`/`_err2`, SQLCODE −104) or Unknown object (`isc_dsql_relation_err`, `isc_dsql_field_err`, `isc_dsql_procedure_err`, other −204/−206) or Other. Line and column come from the status vector: the `isc_arg_number` pairs after `isc_dsql_token_unk_err` or `isc_dsql_line_col_error`, read with a sibling of `has_error_code` in `client.cpp`.
  - `Error` also gains an optional position, so **Run uses the structured position too**; the regex becomes the fallback.
  - Bridge: `DatabaseConnection.Check(sql)` returns `SqlProblem?`.
- **Columns are UTF-8 bytes** (Firebird's lexer counts bytes). `SqlScript.OffsetOf` gets a byte-column mode that walks the line's UTF-8 encoding to a UTF-16 index, surrogates included. A core test with `é` and an emoji before the error pins this, and fixes today's Run underline on non-ASCII lines too.
- **Connection:** `ActiveConnection.Checker`, a lazily opened third session (`OpenAnotherAsync`) with one check at a time.
  - Opened on the first check, closed on disconnect or when no SQL tab on that database remains.
  - If it can't open (too many connections), checking pauses for that database. The status says so once; Run is unaffected.

**What gets checked.**
- `SqlScript.Split` statements (SET TERM already handled), each with a content hash.
- A result cache per tab, keyed by statement text, means unchanged statements are never re-prepared.
- **Skipped** (never prepared):
  - `COMMIT`/`ROLLBACK`/`SET TRANSACTION`/`SET SQL DIALECT`/`SET AUTODDL`/`SET NAMES`
  - isql commands (`SHOW`, `INPUT`, `OUTPUT`, `SET STATS`, …)
  - statements over 64 KB
- **Avoiding false positives:** an object a script creates doesn't exist yet when its later statements are prepared. So once any DDL statement (first keyword CREATE/ALTER/RECREATE/DROP/DECLARE/COMMENT ON/…) comes earlier in the same text, or the tab's open transaction has run DDL, only **Syntax** problems are shown for the statements after it. Unknown-object problems are dropped. A test covers `create table t …; insert into t …` showing nothing.
- **Scheduling:**
  - Runs 600 ms after typing stops.
  - The statement at the caret goes first, then outward; at most 100 prepares per pass, and the rest wait for the next pass.
  - A pass is abandoned (between prepares) as soon as the text changes.
  - Results apply only if that statement's text is still the same.
  - The checker is off when the tab isn't connected, when checking is off in Preferences, and for a file over 1 MB.

**Showing it.**
- `SqlTextEditor.ErrorOffset` becomes a list of problems: a `TextSegmentCollection` of anchored ranges, so squiggles move with edits until the next pass.
  - Range: the token at the position (the existing `Markers` renderer and `DrawWave` with `Brush.Syntax.Error`), or the statement's first token when there is no position.
  - Editing inside a squiggled statement hides that statement's squiggle until it is checked again.
- **Hover** shows the Firebird message, cleaned: drop "Dynamic SQL Error" and "SQL error code = …", keep the rest.
- **F8 / Shift+F8** go to the next/previous problem. The status line shows "2 problems" when there are any.
- A Run error keeps its current underline and inline message, and takes part in the same list.

### Formatter (`SqlFormatter.cs`, pure, lexer-based)
- **Ctrl+Shift+F** (and the editor's context menu) formats the selection's statements, or the whole text, as one undo step. It is skipped while running.
- **Rules:**
  - keywords per `KeywordCase`
  - each major clause on its own line (SELECT/FROM/WHERE/GROUP BY/HAVING/ORDER BY/ROWS/UNION/JOIN …/SET/VALUES/RETURNING)
  - select list and SET list one item per line, indented 4
  - AND/OR in WHERE/ON on their own lines
  - subqueries and parenthesised lists indented
  - CASE/WHEN on lines
  - PSQL BEGIN…END bodies indented by nesting (from `SqlScript`'s block state)
  - DDL column lists one per line
  - comments and blank lines between statements kept; terminators and SET TERM kept
- **Safety invariant, tested:** the formatted text has the **same token sequence** as the input. Only whitespace changes, plus keyword case when the setting says so. Strings, quoted identifiers and comments are byte-identical.
  - A property-style test runs the formatter over every SQL sample in the tests (lexer, script, gallery script, object-editor DDL) and checks the invariant and idempotence (format twice = format once).
  - If the invariant would fail at runtime, the formatter leaves the text unchanged and says so.
- Tests: golden-file cases per rule (`tests/.../SqlEditor/Formatting/*.sql` input/expected).

### Tests for branch 3
- **Core:** `check` on valid SQL returns nothing and runs nothing. Proven with a table whose INSERT would fail a constraint: prepare is clean and no row appears.
- **Core:** syntax/unknown-object kinds and positions on FB5 (Engine13) and on the ODS 12 fixture (Engine12, Firebird 3), plus the byte-column test.
- **App:**
  - checker scheduling with a fake clock and a fake session (debounce, caret-first order, cache, abandonment on edit, stale result dropped)
  - DDL suppression and skipped statements
  - F8 navigation and hover text cleaning
  - settings round-trip and defaults
  - zoom clamp
- **View:** squiggles rendered in both themes; a Preferences window gallery test with no binding errors.

---

## Critical files
- **Core:** `include/firestudio/core/connection.h`, `error.h`, `src/connection.cpp`, `src/firebird/statement.cpp/.h`, `src/firebird/client.cpp/.h`
- **Bridge:** `DatabaseTransaction.*`, `DatabaseConnection.*`, `QueryCursor.*`, new `SqlProblem`
- **App connections:** `IDatabaseSession.cs`, `FirebirdConnector.cs`, `EditorConnection.cs`, `ConnectionManager.cs` (Checker, IsProduction), `SavedConnection.cs`, `JsonListFile.cs` (reused)
- **SQL editor:** `SqlEditorViewModel.cs`, `SqlEditorView.xaml(.cs)`, `SqlTextEditor.cs` (problems list, hover, zoom), `SqlScript.cs` (byte columns), new `SqlChecker.cs`, `SqlFormatter.cs`, `SqlSessionStore.cs`, `QueryHistory*.cs`
- **Shell:** `ShellViewModel.cs` (restore, ConfirmExit, close/disconnect prompts, Preferences, history panel), `IDialogService` (three-way choice), `ThemeService.cs` (font size, runtime theme), `App.xaml.cs` (DI for the stores)
- **Docs:** `roadmap.md` (tick the three items; note the Production flag and Preferences parts done), `docs/architecture.md` (editor transactions, checker connection, persistence files)

## Verification
1. Per branch: `eng\build.cmd Debug` and `Release`; `./eng/run-tests.ps1` in both. All suites green, with view tests in both themes free of binding errors.
2. Manual checks in the app, per branch:
   - **Transactions:**
     - auto-commit off: insert, then select from another tab (the row is not visible), Commit (now visible); Rollback undoes.
     - Snapshot doesn't see another tab's commit until its own Commit.
     - Stop a statement inside a transaction: earlier work is kept.
     - Close, disconnect and quit each ask; Production asks before Commit.
   - **Sessions:**
     - quit with two untitled tabs and one edited file, restart: all three are back, and they attach on connect.
     - Move a tab with the picker.
     - History finds a past query and inserts it; a `CREATE USER … PASSWORD` shows redacted.
   - **Check:**
     - type `select * form t` → squiggle on `form` within a second, with the message on hover.
     - Unknown table squiggled; `create table x…; insert into x…` shows nothing.
     - A non-ASCII line underlines the right token.
     - Ctrl+Shift+F formats one undo step.
     - Ctrl+wheel zooms; Preferences font size and theme apply live and persist.
3. After branch 3: the whole-Phase-2 review by a fresh reviewer (user preference), one fix pass.
