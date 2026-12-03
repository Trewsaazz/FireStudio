# Cancel a running statement — design

The first part of "Query results grid with export" (roadmap, Phase 2): a Stop in the SQL editor,
so a long statement can be cut off instead of waited out.

## Today

- One Firebird attachment per open database, shared by every SQL editor tab, the explorer, the
  data grids and the object editors. The core serializes every call on it with one mutex, so a
  long query in an editor also makes everything else on that database wait.
- Firebird's cancel (`IAttachment::cancelOperation(fb_cancel_raise)`) is per attachment: it stops
  whatever that attachment is running, not one statement.
- A multi-statement run commits each statement as it succeeds.

## Approaches

1. **Cancel the shared attachment.** Smallest change, but Stop may cancel an explorer load or
   another tab's statement, and long queries keep blocking the rest of the UI.
2. **The SQL editor gets its own attachment per database** — *chosen.* Stop only reaches editor
   statements, a long query no longer blocks the explorer and grids, and it is where the editor's
   explicit transactions (the next roadmap item) will live. Costs one extra attachment per
   database while editors run on it.
3. **One attachment per editor tab.** Full isolation, but one attachment per open tab adds up on
   a shared server.

## Design

**Core**
- `Connection::cancel()`: raises Firebird's cancel on the attachment. Callable from any thread
  while another call runs, so it must not wait on the connection's call mutex (guard the
  attachment pointer separately against `close()`). Does nothing if the connection is closed.
- A cancelled statement throws `Error(ErrorKind::Cancelled)` (new kind, mirrored in the bridge's
  `CoreErrorKind`), for both execute and the row fetch loop. Its transaction is rolled back.
- A cancel that arrives when nothing runs must not cancel the next statement. Test this against
  real Firebird; if the flag lingers, only raise while an execute is in progress.

**Bridge**: `DatabaseConnection.Cancel()`.

**App**
- `ExecuteAsync` honours its `CancellationToken`: cancelling it calls `Cancel()` on the
  connection and the task ends with `OperationCanceledException`.
- The editor connection: opened with the database's own `ConnectionSettings` on the first Run in
  any editor tab on that database (no extra attachment unless editors are used), shared by those
  tabs, closed when the database disconnects. If it cannot open, the error shows inline like a
  statement error.
- Stop in one tab never cancels another tab's statement: the editor connection runs one tab's
  statement at a time, and Stop only cancels while that tab's own statement is the one running.

**UI**
- While a run is going, a Stop button (square icon) appears beside the disabled Run button, so a
  double-click on Run cannot hit it; Ctrl+Break also stops. Neither button takes keyboard focus.
  (Changed in the final review from "Run becomes Stop".)
- After a stop: no error text; the summary says it was cancelled, with the elapsed time and, for
  several statements, how many finished ("Cancelled after 2 of 5 statements · 14 s"). Statements
  that finished stay committed; the interrupted one is rolled back; the rest are not run. The
  results keep the last finished statement's rows.

## Non-goals

Cancel for the explorer, data grids or object editors; explicit transactions and Commit /
Rollback; loading more rows, sorting, filtering and copying results (the next sub-items).

## Left to the builder

The exact separate guard in the core; how the long-running test statement is written; string
wording beyond the summary above.
