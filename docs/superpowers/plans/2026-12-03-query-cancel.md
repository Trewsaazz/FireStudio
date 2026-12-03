# Cancel a Running Statement Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Stop in the SQL editor that cancels the running statement through Firebird's cancel, on a connection of the editor's own.

**Architecture:** The core gains `Connection::cancel()` (Firebird's `cancelOperation(fb_cancel_raise)`, guarded so it only fires while a statement runs) and `ErrorKind::Cancelled`. The bridge exposes `DatabaseConnection.Cancel()`. In the app, `ExecuteAsync` honours its `CancellationToken`, and each `ActiveConnection` gets an `EditorConnection`: a second session to the same database, opened on first use, one statement at a time, which every SQL editor tab on that database runs on.

**Tech Stack:** C++20 + Firebird OO API (core, doctest), C++/CLI (bridge), C# / WPF / CommunityToolkit.Mvvm (app, xUnit v3).

**Spec:** `docs/superpowers/specs/2026-12-03-query-cancel-design.md`

## Global Constraints

- Layers are built bottom up as in `docs/adding-a-feature.md`; one commit per task, on `feature/query-cancel`.
- `ErrorKind::Cancelled` is appended last in the core enum and in the bridge's `CoreErrorKind` (the bridge casts by value).
- Every UI string goes in `Resources/Strings.resx`; colours, fonts and sizes from `Theming/` (`ThemeRulesTests`).
- Stop shortcut: Ctrl+Break (WPF reports it as `Key.Cancel` with `ModifierKeys.Control`).
- Summary after a stop: `Cancelled` for one statement, `Cancelled after {0} of {1} statements` for several, followed by the elapsed time through the existing `SqlEditor_SummaryWithTime` (`{0} · {1}`).
- Build `eng\build.cmd Debug`, test `./eng/run-tests.ps1 -Configuration Debug`. The core's network-server test skips locally; that is expected.

## Review Focus

1. **Stop right as a statement finishes:** the next statement on that connection must still run (stale cancel flag). Pinned by the stress test in Task 1.
2. **Stop in tab A while tab B's statement runs on the same database:** B's statement completes; A only stops waiting. Pinned in Task 4.
3. **Disconnect while an editor statement runs:** the disconnect cancels it rather than waiting out the whole query. Pinned in Task 4 (`Dispose` cancels the running statement).
4. **The editor connection cannot open** (server connection limit, password changed): the error shows inline, and the next Run tries to open again. Pinned in Task 4.
5. **Stop pressed twice, or after the run already ended:** no exception, no effect. Pinned in Task 5.

---

### Task 1: Core — `Connection::cancel()` and `ErrorKind::Cancelled`

**Files:**
- Modify: `src/FireStudio.Core/include/firestudio/core/error.h` (add `Cancelled` last)
- Modify: `src/FireStudio.Core/include/firestudio/core/connection.h` (declare `cancel`)
- Modify: `src/FireStudio.Core/src/connection.cpp`
- Modify: `src/FireStudio.Core/src/firebird/client.cpp` (`throw_error` picks `Cancelled`)
- Create: `tests/FireStudio.Core.Tests/cancel_tests.cpp` (add to `FireStudio.Core.Tests.vcxproj`)

**Interfaces:**
- Produces: `enum class ErrorKind { Internal, InvalidArgument, Connection, Database, Cancelled }`;
  `void Connection::cancel() noexcept` — "Asks Firebird to stop the statement running on this connection, from any thread. The running `execute` then throws `Error(Cancelled)`. Does nothing when no statement runs or the connection is closed. Never throws (a failure is logged)."

- [ ] **Step 1: Write the failing tests** in `cancel_tests.cpp`, each on a `TempDatabase`:

```cpp
// Long enough never to finish on its own.
constexpr auto endless = "select count(*) from rdb$fields a, rdb$fields b, rdb$fields c, rdb$fields d";

TEST_CASE("cancel stops a running statement with Error(Cancelled)")
{
    // run endless on std::async; sleep 300 ms; connection->cancel();
    // future.wait_for(30s) == ready (FAIL otherwise, the thread is left behind)
    // future.get() throws Error with kind() == ErrorKind::Cancelled
}

TEST_CASE("the connection runs statements normally after a cancel")
{
    // as above, then execute("select 1 from rdb$database") returns one row
}

TEST_CASE("cancel without a running statement does nothing")
{
    // connection->cancel(); then execute("select 1 from rdb$database") returns one row
    // connection->close(); connection->cancel(); — no throw
}

TEST_CASE("a cancel raised as a statement finishes never fails the next statement")
{
    // thread B: until stop flag, call connection->cancel() in a tight loop
    // thread A: 200 times execute("select 1 from rdb$database"), each either succeeds or throws Cancelled
    // stop B, join; then execute("select 1 from rdb$database") must succeed
}
```

- [ ] **Step 2: Build and run; the tests fail to compile** (`cancel` and `ErrorKind::Cancelled` do not exist).

Run: `eng\build.cmd Debug`
Expected: error C2039 `'cancel': is not a member of 'firestudio::core::Connection'`.

- [ ] **Step 3: Implement.**
  - `throw_error`: when the status's error vector contains `isc_cancelled`, throw `Error(ErrorKind::Cancelled, message)` whatever `kind` the caller passed.
  - `Connection::Impl` gains `std::mutex cancel_mutex; bool running = false; bool cancel_requested = false;`. `cancel()` never takes `impl_->mutex`: under `cancel_mutex`, if `running` it sets `cancel_requested` and calls `attachment->cancelOperation(status, fb_cancel_raise)` (catch and log `FbException`).
  - `Connection::execute`: after taking `mutex`, set `running = true, cancel_requested = false` under `cancel_mutex`; set `running = false` when leaving (scope guard), so a cancel can never be raised outside a statement.
  - Stale flag: a raise that lands after the statement's last check stays on the attachment, and Firebird fails the next call on entry with `isc_cancelled`. So when `execute` catches `Error(Cancelled)` while `cancel_requested` is false, it runs the statement once more (nothing ran: the failure was on entry).

- [ ] **Step 4: Build and run the core tests; they pass.**

Run: `eng\build.cmd Debug; ./eng/run-tests.ps1 -Configuration Debug`
Expected: Core suite passes, including the four new cases.

- [ ] **Step 5: Commit** — `Core: Connection::cancel and ErrorKind::Cancelled`

---

### Task 2: Bridge — `DatabaseConnection.Cancel()`

**Files:**
- Modify: `src/FireStudio.Bridge/CoreException.h` (`CoreErrorKind::Cancelled` last)
- Modify: `src/FireStudio.Bridge/DatabaseConnection.h`, `DatabaseConnection.cpp`
- Test: `tests/FireStudio.App.Tests/Connections/DatabaseConnectionTests.cs`

**Interfaces:**
- Consumes: `Connection::cancel()` (Task 1).
- Produces: `void DatabaseConnection::Cancel()` — any thread; does nothing once disposed; never throws. `CoreErrorKind.Cancelled`.

- [ ] **Step 1: Write the failing test** `Cancel_StopsARunningStatement`: on a temp database, `Task.Run(() => connection.Execute(endless, [], 0))`, wait 300 ms, `connection.Cancel()`; the task faults within 30 s with `CoreException { Kind: CoreErrorKind.Cancelled }`. And `Cancel_AfterDispose_DoesNothing`.
- [ ] **Step 2: Build; it fails to compile** (`Cancel` missing).
- [ ] **Step 3: Implement** `Cancel()`: `if (_connection != nullptr) _connection->cancel();`.
- [ ] **Step 4: Build and run all tests; they pass.**
- [ ] **Step 5: Commit** — `Bridge: DatabaseConnection.Cancel and CoreErrorKind.Cancelled`

---

### Task 3: App session — cancellable `ExecuteAsync`, `OpenAnotherAsync`

**Files:**
- Modify: `src/FireStudio.App/Connections/IDatabaseSession.cs`
- Modify: `src/FireStudio.App/Connections/FirebirdConnector.cs`
- Modify: `tests/FireStudio.App.Tests/Support/Fakes.cs` (`FakeSession`)
- Test: `tests/FireStudio.App.Tests/Connections/EmbeddedDatabaseTests.cs`

**Interfaces:**
- Consumes: `DatabaseConnection.Cancel()` (Task 2).
- Produces:
  - `IDatabaseSession.ExecuteAsync(...)` documented as: "Cancelling the token stops the statement in Firebird; the task then ends with `OperationCanceledException`."
  - `Task<IDatabaseSession> IDatabaseSession.OpenAnotherAsync(CancellationToken cancellationToken = default)` — "Opens another connection to the same database with the same settings. Throws CoreException if it cannot."
  - `FakeSession`: `FakeSession? Another { get; set; }` (what `OpenAnotherAsync` returns; when null a new `FakeSession` with the same database and host), `Exception? OpenAnotherFailure { get; set; }`, `int OpenAnotherCalls`, and `TaskCompletionSource<QueryResultData>? Pending { get; set; }` — when set, `ExecuteAsync` returns a task that completes with `Pending` or ends with `OperationCanceledException` when its token is cancelled; `int CancelledCount` counts those.

- [ ] **Step 1: Write the failing tests** in `EmbeddedDatabaseTests`: `ExecuteAsync_CancelledToken_StopsTheStatement` (endless statement, `cts.CancelAfter(300)`, `await Assert.ThrowsAnyAsync<OperationCanceledException>`, then `select 1 from rdb$database` on the same session works); `OpenAnotherAsync_OpensASecondWorkingSession` (different instance, same `Settings.Database`, runs `select 1 from rdb$database`).
- [ ] **Step 2: Build; it fails to compile.**
- [ ] **Step 3: Implement.** In `FirebirdConnector.Session.ExecuteAsync`, inside the `Task.Run`: register `connection.Cancel` on the token for the duration of `Execute`; translate `CoreException { Kind: Cancelled }` to `OperationCanceledException(cancellationToken)` when the token is cancelled. `OpenAnotherAsync` = `new FirebirdConnector().ConnectAsync(Settings, cancellationToken)`. Update `FakeSession` as in Interfaces.
- [ ] **Step 4: Build and run all tests; they pass.**
- [ ] **Step 5: Commit** — `App: cancellable ExecuteAsync and IDatabaseSession.OpenAnotherAsync`

---

### Task 4: App — `EditorConnection` on every `ActiveConnection`

**Files:**
- Create: `src/FireStudio.App/Connections/EditorConnection.cs`
- Modify: `src/FireStudio.App/Connections/ConnectionManager.cs` (`ActiveConnection.Editor`; `Disconnect` disposes it before the session)
- Test: `tests/FireStudio.App.Tests/Connections/EditorConnectionTests.cs`, `ConnectionManagerTests.cs`

**Interfaces:**
- Consumes: `OpenAnotherAsync`, cancellable `ExecuteAsync`, `FakeSession` members (Task 3).
- Produces:
  - `public sealed class EditorConnection(IDatabaseSession main) : IDisposable`
  - `Task<QueryResultData> ExecuteAsync(string sql, int maxRows, CancellationToken cancellationToken)` — "Runs one statement on the SQL editors' own connection, opened on first use. One statement at a time: cancelling while waiting for another tab's statement just stops waiting; cancelling while running stops the statement. Throws CoreException when the connection cannot open or the statement fails."
  - `void Dispose()` — cancels a running statement, then disposes the opened session (also one whose open completes after `Dispose`).
  - `ActiveConnection.Editor` (`EditorConnection`), created in the constructor from the session.

- [ ] **Step 1: Write the failing tests** (`EditorConnectionTests`, fakes only):
  - `Execute_OpensTheEditorSessionOnce` — two runs, `main.OpenAnotherCalls == 1`, both statements in `another.ExecutedSql`, none in `main.ExecutedSql`.
  - `Execute_OpenFails_ThrowsAndOpensAgainNextTime` — `OpenAnotherFailure = new CoreException("too many", CoreErrorKind.Connection)`; first run throws it; clear the failure; second run succeeds; `OpenAnotherCalls == 2`.
  - `Cancel_WhileWaiting_LeavesTheRunningStatementAlone` — `another.Pending` set; run A starts; run B starts with its own token; cancel B → B throws `OperationCanceledException`, A still pending, `another.CancelledCount == 0`; complete `Pending` → A returns its result.
  - `Cancel_WhileRunning_CancelsIt` — `another.CancelledCount == 1`.
  - `Dispose_CancelsTheRunningStatementAndClosesTheSession` — `another.CancelledCount == 1`, `another.DisposeCount == 1`.
  - In `ConnectionManagerTests`: `Disconnect_ClosesTheEditorSession`.
- [ ] **Step 2: Build; it fails to compile.**
- [ ] **Step 3: Implement** with a `SemaphoreSlim(1, 1)` (`WaitAsync(token)`, released in `finally`), the open task cached only once it succeeds, and a `CancellationTokenSource` linked to the caller's token for the running statement, so `Dispose` can cancel it.
- [ ] **Step 4: Build and run all tests; they pass.**
- [ ] **Step 5: Commit** — `App: EditorConnection, the SQL editors' own connection per database`

---

### Task 5: SQL editor — Stop

**Files:**
- Modify: `src/FireStudio.App/Features/SqlEditor/SqlEditorViewModel.cs`, `SqlEditorView.xaml`
- Modify: `src/FireStudio.App/Resources/Strings.resx`
- Create: `third_party/lucide/icons/square.svg` (Lucide's `square`), then `./eng/generate-icons.ps1` → `Icon.Square`
- Test: `tests/FireStudio.App.Tests/Features/SqlEditor/SqlEditorViewModelTests.cs`, `SqlEditorViewTests.cs`

**Interfaces:**
- Consumes: `ActiveConnection.Editor.ExecuteAsync(sql, MaxRows, token)` (Task 4); `FakeSession.Another` / `Pending`.
- Produces: `IRelayCommand StopCommand` (can execute while `IsRunning`); strings `SqlEditor_Stop` = `Stop`, `SqlEditor_StopTip` = `Stop the running statement (Ctrl+Break). Statements that already finished stay committed.`, `SqlEditor_Cancelled` = `Cancelled`, `SqlEditor_CancelledAfter` = `Cancelled after {0:N0} of {1:N0} statements`.

- [ ] **Step 1: Update the existing tests and write the failing ones.** Existing `SqlEditorViewModelTests` set `_session.Another = _editorSession` and assert on `_editorSession` (the editor no longer runs on the main session). New:
  - `Run_UsesTheEditorConnection` — `_session.ExecutedSql` stays empty.
  - `Stop_CancelsASingleStatement` — `Pending` set; start Run; `StopCommand.Execute`; await → `Summary` starts with `Cancelled · `, `ErrorMessage` null, `IsRunning` false.
  - `Stop_DuringScript_ReportsHowManyFinished` — three statements, `Query` answers the first, `Pending` set before the second; stop → `Summary` starts with `Cancelled after 1 of 3 statements · `; only two statements were sent; the results show the first statement's rows.
  - `Stop_IsOnlyAvailableWhileRunning`, and `Stop_Twice_DoesNothingMore` (second `Execute` throws nothing).
  - `SqlEditorViewTests`: Ctrl+Break is bound to `StopCommand`; while running the Stop button is visible and Run is not.
- [ ] **Step 2: Build and run; the new tests fail.**
- [ ] **Step 3: Implement.** A `CancellationTokenSource` per run; `RunAsync` runs each statement through `Connection.Editor`; `OperationCanceledException` ends the loop as cancelled (no `ErrorMessage`); the summary uses `SqlEditor_Cancelled` / `SqlEditor_CancelledAfter`. In the view, the Run and Stop buttons share the spot (`Button.Danger` style, `Icon.Square`), swapped on `IsRunning`; `<KeyBinding Key="Cancel" Modifiers="Control" Command="{Binding StopCommand}" />`. Update `SqlEditor_RunTip` and the view model's header comment to mention Stop.
- [ ] **Step 4: Build and run all tests; they pass.** Then run the app (`run` skill) on a database, start the `endless` statement, press Ctrl+Break, and check the summary and that the explorer stays usable during the run.
- [ ] **Step 5: Commit** — `App: Stop in the SQL editor (Ctrl+Break)`

---

### Task 6: Docs and finish

**Files:**
- Modify: `roadmap.md` (tick "Cancel a running statement", naming `feature/query-cancel`), `docs/architecture.md` (the editor connection and cancel, next to the existing connection/threading notes)

- [ ] **Step 1:** Update the docs; build Debug and Release, run both test configurations; all pass.
- [ ] **Step 2: Commit** — `Docs: cancelling statements and the editor connection; roadmap ticks it`
- [ ] **Step 3:** Merge `--no-ff` into `main`, push, delete `feature/query-cancel` locally and on GitHub.
