# Script executive — design

"Script executive — run multi-statement DDL/DML scripts as a unit" (roadmap, Phase 2): run a whole
script, from a SQL tab or straight from a file, with a choice of transaction model, a choice of
what happens on an error, a log of every statement, and isql's own commands carried out instead
of sent to Firebird.

## Today

- Run (Ctrl+Enter, F9) runs the statement at the caret, or every statement of the selection, split
  by `SqlScript.Split` (SET TERM and PSQL bodies handled). There is no way to run the whole text
  without selecting it.
- Each statement commits on its own (auto-commit) or goes into the tab's transaction. Typed COMMIT,
  ROLLBACK and SET TRANSACTION are carried out by the editor.
- The run always stops at the first error ("Statement 3 of 12 failed"); only the last result with
  rows is shown; there is no per-statement log or progress.
- Other isql commands (SHOW, SET AUTODDL, INPUT, CONNECT, CREATE DATABASE …) are sent to Firebird
  and fail. `SqlChecker` already knows them, but only to skip them when checking.
- Errors reach C# as a message and a kind only: no GDS code, SQLCODE or SQLSTATE. The statement
  type Firebird reports after prepare is read in the core but not exposed.
- `Connection::create` exists in the core and bridge but nothing in the app can reach it.

## Approaches

1. **Extend the editor's Run loop.** Least code, but the loop already mixes transaction handling,
   history and result display; adding modes, pausing, INPUT and file streaming to it makes it
   unmaintainable, and the Phase 7 command-line tool could not reuse it.
2. **A UI-free script engine, used by the editor and by a Script Run document** — *chosen.* One
   runner with a host interface for everything that needs the user (confirmations, error
   decisions, connecting, files). The editor's Run, Run Script and file runs all go through it,
   and so can the command-line tool later.
3. **Shell out to isql.** Exact isql behaviour for free, but needs a Firebird install, gives no
   per-statement results, no pause/retry, no grid results, and cannot use the app's connections.

## Design

**Core**
- Structured errors: `Error` carries the status vector's GDS codes (in order), SQLCODE
  (`isc_sqlcode`) and SQLSTATE (`fb_sqlstate`), read in `throw_error` before the status is
  dropped. Mirrored in the bridge's `CoreException` (`GdsCodes`, `SqlCode`, `SqlState`).
- Statement type: `QueryResult::statement_type`, Firebird's own type for the statement that ran
  (select, select for update, insert, update, delete, DDL, execute procedure, set generator,
  savepoint, start transaction, commit, rollback, other).
- isql's AUTODDL in the core: `QueryOptions::ddl_in_own_transaction`. A statement run through a
  `Transaction` is prepared there; when Firebird says it is DDL (or SET GENERATOR), it runs in a
  transaction of its own that commits at once, and the explicit transaction is left as it was.
  One call, so nothing can run between the prepare and the execute. (Changed while planning the
  core: a separate `prepare()` returning a statement handle was the first idea; it needed handle
  lifetimes across connection close for no gain, since a script runs each statement once.)
- No lean execute path: `refine_declared_types` only does work for NUMERIC/DECIMAL columns, so a
  statement without result columns already costs nothing there.
- `Connection::create` takes the database's default character set apart from the connection's
  (today both come from `ConnectionParameters::charset`), for CREATE DATABASE … DEFAULT
  CHARACTER SET.
- Engine behaviour, measured with tests on both bundled engines — Engine13 (Firebird 5, a new
  database) and Engine12 (Firebird 3.0, a copy of the ODS 12 fixture) — not assumed (Firebird 4
  databases open in Engine13, so there is no separate Firebird 4 engine to measure):
  (a) create a table then insert into it in one transaction; (b) create a table then
  add an index / foreign key to it in one transaction; (c) the GDS codes of DROP on a missing
  table, view, procedure, function, trigger, index, generator, exception, domain, package and
  role. (a) and (b) decide the one-transaction warning; (c) the harmless-error list.
  Measured (identical on both engines, details in the milestone 1 plan): (a) fails — DML cannot
  see a table or column created in its own transaction until commit; (b) works. So in
  one-transaction mode the runner warns before running a script whose DML uses an object it
  created or altered, and offers isql-compatible mode instead.

**Bridge**: `QueryResultData.StatementType`; `DatabaseTransaction.OpenQuery` / `Execute` take
`ddlInOwnTransaction`; `DatabaseConnection.Create(settings, pageSize, defaultCharset)`; the new
`CoreException` properties.

**App — session**: `IDatabaseTransaction.OpenQueryAsync(sql, maxRows, ddlInOwnTransaction, …)`
and the same on `EditorTransaction`; `IDatabaseConnector.CreateDatabaseAsync` (settings, page
size, default charset). Fakes follow.

**App — engine** (`Features/Scripts/`, no WPF)
- `ScriptCommands.Classify(statement)` → a parsed `ScriptCommand`: SET TERM, COMMIT/ROLLBACK
  [WORK] [RETAIN], SET TRANSACTION, SET AUTODDL, SET BAIL, SET NAMES, SET SQL DIALECT,
  SET ROWCOUNT/MAXROWS, INPUT, OUTPUT, CREATE DATABASE, CONNECT, DROP DATABASE, EXIT, QUIT, display
  settings (skipped with a note), SHELL/EDIT/HELP (refused), or SQL. `SET TIME ZONE`, `SET BIND`,
  `SET DECFLOAT`, `SET ROLE`, `SET TRUSTED ROLE`, `SET SESSION …`, `SET STATEMENT TIMEOUT`,
  `SET GENERATOR` and `SET STATISTICS INDEX` are SQL. `SqlChecker.IsClientStatement` uses it.
- `ScriptReader`: statements from a `TextReader` in chunks, by the rules of `SqlScript.Split`
  (split the buffer, keep all but the last statement, carry the rest), with file offsets and
  line numbers; memory flat in the file size.
- `ScriptOptions` (per tab, defaults in Preferences):
  - Mode: **isql-compatible** (default: statements run in the script transaction with
    `ddl_in_own_transaction`, so DDL commits at once and the rest collects; AUTODDL OFF turns
    the option off), **one transaction**, **each statement**.
  - On error: **pause and ask** (editor default), **stop** (file default), **continue**; plus
    **ignore harmless errors** (DROP of a missing object). SET BAIL ON/OFF switches stop/continue.
  - At the end (isql and one-transaction modes): **commit if no errors, else ask** (default),
    **always ask**, **leave open** (it becomes the tab's transaction, with the existing chip and
    Commit / Roll Back).
  - Commit every N statements (off by default); rows kept per result (1,000).
- `ScriptRunner`: running / paused / stopped / finished. Works through `IScriptHost`
  (confirmations, the pause decision — retry with new text, skip, skip all, stop — connect,
  create database, open INPUT and OUTPUT files, end-of-script choice). Reports throttled progress
  (about 10 a second) and a `ScriptLogEntry` per statement; keeps every failure and skip and the
  first 50,000 successes, then only counts. Notifies schema changes after committed DDL. A failed
  statement inside a transaction is undone by Firebird's statement savepoint, so continuing is
  safe.
- Continue: a stopped or failed run remembers where it ended; Continue starts there.
- INPUT: path relative to the including file, nested, loops refused; log entries say file:line.
- CREATE DATABASE and CONNECT ask first, then move the script (and the tab) to that database;
  CREATE DATABASE offers to save the connection; credentials from a script are never saved
  silently. DROP DATABASE needs the database name typed, and is refused on a production
  connection. EXIT commits, QUIT rolls back.
- Production: one confirmation before the run, with counts ("412 statements — 30 DDL, 380 DML").
- History: one entry per script run, plus one per failed statement.
- The editor's Run (Ctrl+Enter) goes through the runner too, with the tab's own transaction
  setting and stop on error, so its behaviour does not change.

**UI — SQL editor**
- Run Script (F5): the whole text, or the selection. Run from Caret (Shift+F5). Continue, after a
  stopped or failed run. In the Query menu and the command registry.
- A script options flyout on the toolbar (mode, on error, at the end, commit every N).
- The results area becomes tabs: Results 1…N (one per SELECT, up to 20; the last one keeps its
  query open for Load more) and Log (virtualized: #, status, line, statement, outcome, time,
  message; filter All / Errors / Skipped; double-click goes to the statement; copy; Save Log as
  text or CSV).
- Progress: "Statement 37 of 412 · 00:12 · 2 errors", a determinate bar, the taskbar button's
  progress, a flash when it ends in the background.
- Gutter marks per statement (ran, failed, running, skipped) on text anchors that survive edits;
  F8 / Shift+F8 also visit script failures.
- The editor is read-only while a script runs, except while paused: then a banner shows the error
  with Retry (reads the edited statement again), Skip, Skip All Errors and Stop.

**UI — Run Script File** (Query menu): a Script Run document — file, size, encoding (BOM, then
strict UTF-8, then the SET NAMES charset in the first statements, then the ANSI code page;
changeable before the run), target database, options, progress by bytes and statements, the same
Log, Results and pause banner, and Open in Editor at a statement's line. The same encoding
detection is used when opening `.sql` files in editor tabs. Target: 2,000 single-row INSERTs a
second on the embedded engine, measured by a benchmark test.

## Non-goals

Dialects 1 and 2; isql's display settings (SET LIST, WIDTH, ECHO …); SET STATS / PLAN / PLANONLY
(for the execution plan viewer); batching INSERTs into IBatch or EXECUTE BLOCK; the command-line
tool itself (Phase 7); running a script on several databases at once.

## Left to the builder

The exact names of the new core and bridge types; how the streaming reader finds safe split
points; the log entry cap's exact number if memory measurements say otherwise; string wording
beyond the examples above.
