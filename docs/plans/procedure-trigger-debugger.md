# Stored procedure and trigger debugger

Status: Phases 0–7 are implemented on branch `feature/procedure-trigger-debugger`, including functions, packages, T2 recorded frames, DDL triggers, multi-trigger chains, DML statement row-source planning, conditional/hit-count/logpoint breakpoints, Context variables, time travel (timeline, Step back, Re-run to here, Set value with divergence check), trace budget ring-buffer UI, elapsed timer, idle auto-stop, GDS error explanations, remote run-ahead labels, and Show generated SQL. Owner decision D7 is resolved (`ILicenseService` has no tiers yet). Still unrun: manual UI walkthrough on both engines, remote FB5 server tests (`FIRESTUDIO_TEST_SERVER` unset because an external process occupies port 3050), and `firebird.conf` timeout / FB4 profile checks. Roadmap item: Phase 2, "Stored procedure/trigger debugger - breakpoints, step-through, variable inspection" (docs/roadmap.md).
Base: branch `feature/procedure-trigger-editor`, including ProcedureEditorViewModel, TriggerEditorViewModel, PsqlBodyBinding and `describe_procedure`/`describe_trigger` (Core, Bridge, App).

Tags used below:
- **[V: file]** means the fact was read in the repo or in the Firebird docs. FB5 docs are in `third_party/firebird/5.0.4.1812/doc`, FB3 docs in `third_party/firebird-engine12/3.0.14.33856/doc`.
- **[S#]** means Phase 0 spike item # must measure it before anyone relies on it.

---

## 1. Goal

A FireStudio user can debug a stored procedure, a trigger, a stored function or a package routine. This works against a Firebird 3 database (Engine12) and a Firebird 5 database (Engine13), embedded or on a server. The user can:
- set breakpoints in the PSQL body, with optional conditions, hit counts and log messages;
- run, pause, step into, step over, step out and run to cursor;
- see every variable, parameter, NEW/OLD field, cursor field and output parameter at every step, with changed values highlighted;
- evaluate expressions and watches, which can read the data the routine itself changed;
- see the call stack, the rows the routine returned, and handled and unhandled exceptions with their position;
- go back to any earlier step (time travel), and re-run with a changed value.

The database is never changed. Everything runs in a transaction that is always rolled back.

## 2. Non-goals (and why)

- **Debugging inside the server's own execution of a routine called by another application.** Firebird has no PSQL debug API. The FB5 profiler gives only line and column hit counts and times, after the fact, and has no variable values [V: README.profiler.md].
- **Live "set variable" in the middle of a run.** PSQL can only assign a local variable from code inside its own frame. To support it, every statement would need an assignment for every in-scope variable, which multiplies code size. Instead, "Set value" re-runs with an override at that exact hit (section 7.9). For deterministic code the result is the same.
- **Committing the effects of a debug run.** There is no commit path (owner decision D1).
- **Debugging an EXECUTE BLOCK typed in a SQL editor.** The engine built here can run it unchanged, but wiring it into SqlEditorViewModel is a follow-up.
- **Instrumenting EXECUTE STATEMENT text, UDR/external routines and legacy UDFs.** These run for real, are listed before the run, and are shown as "not instrumented".
- **Remote FB3 server testing in CI.** The test server script starts the newest kit, which is FB5 [V: eng/start-test-server.ps1]. FB3 remote behaviour is assumed to match FB3 embedded plus the remote run-ahead measured on FB5.

## 3. Why the design looks like this: verified Firebird constraints

| Fact | Source |
| --- | --- |
| No debug API. The profiler (FB5 only) is post-hoc: line/col counts and times, no values. Its PLG$PROF_* tables are created on first use and flushed in an autonomous transaction, so it leaves persistent side effects. | [V: FB5 README.profiler.md] |
| The ProfilerSession plugin interface has `beforePsqlLineColumn`. That is a possible native line hook, but FB5 only, server-side install only, and without values. | [V: FirebirdInterface.idl] |
| EXECUTE BLOCK with RETURNS is a selectable statement. Each SUSPEND hands one row to the client, and the engine waits until the client fetches again. This holds on FB3 and FB5. | [V: README.execute_block.txt, both] |
| Subroutines (DECLARE PROCEDURE/FUNCTION) are allowed in EXECUTE BLOCK. They can be used in SQL inside the block (for example `select ... from get_tables`, or a sub-function in an expression). They cannot be nested. | [V: README.subroutines.txt, both] |
| FB3: a subroutine "may not directly access or use variables, cursors or another subroutines of the main statements". FB4+: subroutines may be recursive and may call other subroutines. FB5: subroutines may use the main block's variables. | [V: FB3 and FB5 README.subroutines.txt] |
| A procedure created in an uncommitted transaction can be executed in that transaction on both engines. A table created in an uncommitted transaction cannot be used by DML until commit. | [V: tests/FireStudio.Core.Tests/script_engine_tests.cpp, measured] |
| `OpenStatement::read()` reads one row ahead ("Read one more to know whether the cursor has ended"), so the engine would run one SUSPEND ahead. | [V: src/FireStudio.Core/src/firebird/statement.cpp] |
| Every FireStudio transaction is NOWAIT. | [V: statement.cpp:660] |
| Context variables live in the USER_SESSION and USER_TRANSACTION namespaces. A value holds at most 32765 bytes, there are at most 1000 variables per context, and setting NULL deletes the variable. | [V: README.context_variables2.txt] |
| MON$ snapshots are frozen per transaction, and taking one holds a global lock. | [V: README.monitoring_tables.txt, both] |
| Error context: SQLCODE, GDSCODE and SQLSTATE in WHEN handlers exist on FB3. `RDB$ERROR(...)` is FB4+. | [V: both kits' docs] |
| HEX_ENCODE, BASE64_ENCODE and BLOB_APPEND are FB5 only. | [V: FB5 builtin docs; absent in FB3] |
| Statement timeouts and session idle timeouts are FB4+. The statement timer keeps running between fetches. A client cannot raise a config-level value. | [V: README.statement_timeouts.txt, README.session_idle_timeouts.txt] |
| `SET STATEMENT TIMEOUT` and `SET SESSION IDLE TIMEOUT` are management statements. | [V: README.management_statements_psql.md] |
| Autonomous transactions commit on their own and inherit the parent's isolation and lock timeout. | [V: README.autonomous_transactions.txt] |
| The stack trace is isc_stack_trace 335544842, a string of at most 2048 bytes ("At procedure 'X'", "At trigger 'T'"). | [V: README.PSQL_stack_trace.txt] |
| DDL trigger context: `RDB$GET_CONTEXT('DDL_TRIGGER', ...)`. Database triggers: CONNECT, DISCONNECT, TRANSACTION START/COMMIT/ROLLBACK. | [V: README.ddl_triggers.txt, README.db_triggers.txt] |
| LEAVE [label] works on WHILE, FOR SELECT and FOR EXECUTE STATEMENT. | [V: README.leave_labels.txt] |
| CONTINUE is a keyword in both kits. Its exact semantics are not documented in the local kits. | [V: README.keywords.txt; semantics unverified] |
| Hex literals and `TYPE OF COLUMN` exist in both kits. | [V: README.hex_literals.txt, README.column_type_psql.txt] |
| FireStudio ships udr_engine.dll for Engine13 only. | [V: eng/Firebird.props] |

**Conclusion.** The only mechanism that works on both engines, embedded and remote, without installing anything on the server, is this:
- FireStudio rewrites the routine into an instrumented, selectable EXECUTE BLOCK.
- Every statement first SUSPENDs a trace row.
- The client pauses simply by not fetching the next row. The engine then sits inside the generated code, right before the user's statement.
- Everything runs in one dedicated transaction that is always rolled back.

## 4. Approach and alternatives

**Chosen approach: instrumented execution with a full trace, in a sealed transaction on a dedicated attachment.**
1. The App-side PSQL front end parses the routine body and writes one EXECUTE BLOCK.
2. The block runs on a separate attachment (`OpenAnotherAsync`) in a transaction that FireStudio never commits.
3. Before each statement the block SUSPENDs a STEP row. After each statement that assigns something, it SUSPENDs VAR rows with the new values.
4. Called routines are cloned into the block as instrumented subroutines (frames) and relay their rows to the caller.
5. Core reads rows one at a time, with no look-ahead, and stops at the first row that matches a stop rule (breakpoint location, step depth, pause request).
6. The client keeps the whole trace, so it can show the state at any step and go back in time.

Alternatives considered and rejected:
- **FB5 profiler (in-process or plugin).** FB5 only, values unavailable, persistent PLG$ tables.
- **Custom ProfilerSession plugin that blocks in `beforePsqlLineColumn`.** FB5 only, embedded only (a server would need a native install), no values, and a crash risk inside the engine.
- **Blocking UDR function as a pause hook.** Embedded only. Engine12 has no udr_engine shipped [V: eng/Firebird.props]. It would add native code to the engine process and a DDL declaration in the user's database. Pausing by not fetching already gives a free, exact pause.
- **Polling MON$CALL_STACK from a second attachment.** It shows the line but no local variables, cannot pause, and each snapshot takes a global lock.
- **ALTER the real routines in the debug transaction (alter in place).** This is DDL on the user's metadata. Measured in S9: uncommitted DDL leaks to other attachments, which ran the new bodies, while the altering transaction kept the old ones. Rejected outright.

## 5. User walkthrough

1. The user opens procedure `ADD_ORDER` in its editor (existing ProcedureEditorView).
2. They click the gutter left of the line numbers, or press **F9** on a line. A breakpoint dot appears. On a blank or comment line, the breakpoint moves to the next line that starts a statement.
3. They press **F5** (local to debuggable editors), or choose Debug > Start debugging.
   - Without unapplied changes, the launch dialog opens straight away.
   - If the editor text differs from the database, a banner in the dialog says "Debugging the text in the editor (not applied)" (D2).
4. The launch dialog shows:
   - **Parameters:** a grid with name, type and value. Each value has a NULL toggle and is remembered per routine.
   - **Before running, FireStudio found:** a list from the side-effect scanner, for example "GEN_ID(SEQ_ORDERS) - sequence changes are not rolled back", "Trigger ORDERS_BI will fire, not instrumented", "IN AUTONOMOUS TRANSACTION at line 40 - contained in the debug transaction".
   - **Options (collapsed):** transaction (read-write by default; read-only by default on production connections, D3), lock wait (no wait / N seconds), contain autonomous transactions (on), break on handled exceptions (off), break at entry (off).
   - Buttons: **Start** and Cancel.
5. The bottom **Debug** panel opens (Ctrl+Alt+B toggles it). The status bar shows "Debugging ADD_ORDER - transaction open, will be rolled back".
6. Execution stops at the breakpoint. The current statement gets a background band and an arrow in the gutter. The editor body is read-only while the session runs.
   - **Variables tab:** frame parameters, locals, output parameters, cursors. Values that changed on the last step are shown bold with a dot.
   - **Call Stack tab:** frames, with the frame's statement and line.
7. **F10** steps over. **F11** on `EXECUTE PROCEDURE CALC_DISCOUNT(...)` steps into it:
   - CALC_DISCOUNT opens in its own editor (or a read-only source tab for functions and package routines) at the current statement.
   - The caller's line is shown with a lighter band.
   - **Shift+F11** steps out.
8. The user hovers `:total`, and a tooltip shows its value. On the Watch tab they add `(select count(*) from order_lines where order_id = :id)`. It is evaluated in the debug transaction, so it sees rows the routine inserted.
9. A handled exception enters a WHEN block. The Output tab logs "Handled: GDSCODE 335544665 (unique key violation) at line 31". If "break on handled exceptions" is on, execution pauses at the handler.
10. **Ctrl+Shift+F11** steps back. The timeline slider in the panel jumps to any earlier step, and the variables show the values at that step. In the past, table expressions are labelled "data as of now". "Re-run to here" restarts and stops at that exact step, so the data is live again.
11. The user right-clicks a variable and chooses **Set value...**, enters 0, and confirms "Re-run with this value at hit 3 of line 22". The run restarts, and FireStudio checks that the trace up to that point is identical.
12. **Ctrl+Shift+F5** restarts. **Shift+F5** stops: the debug transaction is rolled back and the attachment closed, and the status bar says "Debug run rolled back".
13. **Triggers:** in TriggerEditorView, F5 opens the launch dialog with:
    - the event (INSERT, UPDATE or DELETE, from those the trigger handles);
    - the row source: "From a statement" (for example `update customers set status = 'X' where id = 5`) or "Pick and edit a row";
    - "Fire all active triggers of this table and event in order".
    The debugger then steps through the trigger body with NEW and OLD shown as variables.

## 6. Shortcuts

**Constraints:**
- CommandRegistry throws on a duplicate gesture [V: Commands/CommandRegistry.cs].
- F5, Shift+F5 and Ctrl+F5 are global SQL script commands.
- F9 and Ctrl+Break are local KeyBindings in SqlEditorView and QueryBuilderView.
- F8 and Shift+F8 are handled inside SqlTextEditor, so they also work in PSQL bodies.
- Free globally: F9 (only local uses), F10, F11, Shift+F11, Ctrl+F10, Ctrl+Alt+B, Ctrl+Shift+F5, Ctrl+Shift+F11.

| Command id | Action | Gesture | Where bound |
| --- | --- | --- | --- |
| `debug.start` / `debug.continue` | Start, or continue when paused | F5 | Local KeyBinding on ProcedureEditorView, TriggerEditorView, PsqlSourceView and DebugPanelView. Registered without a gesture; the menu shows "F5" through a new display-only `AppCommand.LocalGestureText`. |
| `debug.stop` | Stop and roll back | Shift+F5 | Local, as above |
| `debug.restart` | Restart | Ctrl+Shift+F5 | Global registry |
| `debug.toggleBreakpoint` | Toggle breakpoint | F9 | Global registry. In SQL editor tabs the local F9 (Run) still wins, because the local binding is reached first. |
| `debug.stepOver` | Step over | F10 | Global registry. WPF reports F10 as `Key.System`; Phase 4 must check that the registry's KeyGesture matches it. If not, add a PreviewKeyDown handler in MainWindow that maps SystemKey F10 to the command. |
| `debug.stepInto` | Step into | F11 | Global |
| `debug.stepOut` | Step out | Shift+F11 | Global |
| `debug.runToCursor` | Run to cursor | Ctrl+F10 | Global |
| `debug.stepBack` | Step back (time travel) | Ctrl+Shift+F11 | Global |
| `debug.pause` | Pause | none (toolbar, menu) | Not applicable |
| `view.debug` | Show the Debug panel | Ctrl+Alt+B | Global (matches Ctrl+Alt+L/O/D/H) |

The owner should approve this scheme (D5). Check that a local KeyBinding whose command cannot execute lets the key fall through to the window binding (Phase 4 UI test).

## 7. Execution model (the core of the design)

### 7.1 Frames and transports

A **frame** is one execution of a routine body: the entry routine, a cloned callee, a user subroutine or an emulated trigger body. Each frame is generated in one of three modes.

- **Live (T1, yield).** The frame SUSPENDs trace rows. Used for:
  - the entry routine;
  - every callee reached through `EXECUTE PROCEDURE p(...) [RETURNING_VALUES ...]`;
  - `FOR SELECT <cols> FROM p(args) [AS alias] INTO ... DO`, when the FROM clause is exactly one selectable procedure with no join, WHERE, GROUP BY, ORDER BY, ROWS or UNION;
  - `var = f(args);` and `RETURN f(args);`, where the function call is the whole right-hand side.

  Callee rows are relayed by the caller, for example `FOR SELECT FS$K, FS$D, ... FROM FS$P3(:a, :b, FS$D + 1) INTO :FS$K, ... DO IF (FS$K <> 9) THEN SUSPEND; ELSE <copy outputs>;`. The final row (kind RETURN = 9) carries the callee's output parameters back.
- **Recorded (T2, buffer).** For calls the client cannot pause in: functions inside any other expression, procedures inside complex SQL.
  - The frame appends compact text events to `USER_TRANSACTION` context variables `FS$B<n>` (32765 bytes each, with a configurable cap on the number of variables, default 900).
  - The caller drains them after the enclosing user statement with a DRAIN emission. The client reads them as "recorded" frames that can be replayed step by step but were not paused live.
  - If the enclosing statement fails, the client reads the buffers with a control query in the same transaction [S13: are context variables kept after the statement savepoint is undone?].
  - Overflow writes a `TRUNCATED` marker, and the client shows "recording truncated after N events".
- **Uninstrumented.** EXECUTE STATEMENT, UDR/external routines, legacy UDFs, callees deeper than the engine allows, callees whose body uses something the instrumenter does not support, and routines the user excluded. They run for real. The trace shows "Called X (not instrumented: <reason>)".

**Engine depth rules:**
- FB4+: clones may call clones, including recursion, so any depth is instrumented.
- FB3: subroutines cannot call subroutines [V]. So only frames called directly from the entry body are cloned (including from emulated trigger bodies). Their callees run as the real routines, labelled "not instrumented on Firebird 3 (nested calls)". The same applies to a callee with its own subroutines, and to package routines that call private package routines (private routines cannot be called from outside the package, so the clone would not compile).
- FB5: a callee whose own subroutine uses the callee's variables cannot be hoisted to block level, because the variables would no longer be in scope. It runs uninstrumented.

### 7.2 Trace row shape

The block's RETURNS (prefix `FS$`; if the user's code uses `FS$`, the generator picks `FS1$`, `FS2$`...):

```
FS$K  SMALLINT         -- kind: 1 ENTER, 2 STEP, 3 VAR, 4 LEAVE, 5 RESULT (user SUSPEND), 6 HANDLER,
                       --       7 CALL_UNINSTRUMENTED, 8 DRAIN_CHUNK, 9 RETURN, 10 EXIT, 11 CURSOR
FS$D  INTEGER          -- frame depth (0 = entry); a constant per frame, passed to clones as input FS$DIN
FS$S  INTEGER          -- statement id, unique in the whole block (encodes routine + statement)
FS$V  SMALLINT         -- variable index within the frame (VAR, CURSOR)
FS$T  VARCHAR(4000) CHARACTER SET UTF8   -- value as text (or handler message, drain chunk)
FS$B  VARCHAR(4000) CHARACTER SET OCTETS -- value bytes (OCTETS / NONE strings, binary BLOB prefix)
FS$N  DOUBLE PRECISION -- FLOAT/DOUBLE values, exact
FS$L  BIGINT           -- full length when truncated (chars or bytes), or GDSCODE for HANDLER
```

The 4000 limit comes from the "maximum recorded length" setting, minimum 256. Generated code only sets the columns that matter for the kind; the client ignores the others. Row size is about 20 KB, under the 64 KB message limit.

Capture expression per declared type. The generator knows each variable's type from the declaration. Domains and `TYPE OF [COLUMN]` are resolved through `describe_statement("select cast(null as <type>) from rdb$database")` [S8].

| Type | Capture |
| --- | --- |
| SMALLINT/INTEGER/BIGINT/INT128/NUMERIC/DECIMAL/DECFLOAT/DATE/TIME/TIMESTAMP (+ TZ)/BOOLEAN | `FS$T = CAST(x AS VARCHAR(64))` |
| FLOAT/DOUBLE | `FS$N = x` |
| CHAR/VARCHAR with a real character set | `FS$T = SUBSTRING(x FROM 1 FOR m); FS$L = CHAR_LENGTH(x)` |
| CHAR/VARCHAR CHARACTER SET OCTETS or NONE | `FS$B = CAST(SUBSTRING(x FROM 1 FOR m) AS VARCHAR(m) CHARACTER SET OCTETS); FS$L = OCTET_LENGTH(x)` [S8: is a NONE to OCTETS cast allowed?] |
| BLOB SUB_TYPE TEXT | `FS$T = SUBSTRING(x FROM 1 FOR m); FS$L = CHAR_LENGTH(x)` |
| Binary BLOB | Same as above with `FS$B` / OCTET_LENGTH |

NULL is a NULL `FS$T`/`FS$B`/`FS$N`. The client knows from the type which column to read, so NULL and empty string stay distinct. In T2 text events, binary values are hex on FB5 (HEX_ENCODE) and "<n bytes>" on FB3.

### 7.3 Statement rewriting rules (instrumenter)

For every PSQL statement `s` with id `i` (each line below is one rule):
- Emit `FS$K = 2; FS$S = i; SUSPEND;` before `s`. This is the pause point.
- After any statement with assignment targets, emit one VAR row per target. Targets come from: assignment; `SELECT ... INTO`; `FETCH ... INTO`; `FOR SELECT ... INTO` (at the start of each iteration); `EXECUTE STATEMENT ... INTO`; `RETURNING_VALUES`; `RETURNING ... INTO`; `NEW.x = ...`; `DECLARE ... = default` (at frame entry). FOR SELECT ... AS CURSOR c: emit a CURSOR row for each field of `c` the body references, after each fetch.
- Frame entry: ENTER, then a VAR row for every parameter and every initialised local.
- `WHILE (c) DO s` becomes `[label:] WHILE (TRUE) DO BEGIN <STEP i> IF (c) THEN <s'> ELSE LEAVE; END`. The original label stays on the new loop, so user LEAVE and CONTINUE keep their target. A NULL condition leaves the loop, as in the original.
- `IF (c) THEN a ELSE b`: STEP before; the branch taken is inferred from the next STEP.
- User `SUSPEND` (statement i): `<STEP i> FS$K = 5; SUSPEND;`. The client takes the output parameters from its folded state as the result row. For a clone that is a selectable callee, the clone also SUSPENDs its user columns in a kind 5 row, so the relaying caller can run its own loop body (`INTO` the real target variables).
- `EXIT`: `<STEP i> FS$K = 10; SUSPEND; EXIT;`.
- End of body: a LEAVE row (kind 4). A clone's RETURN row carries the outputs.
- `EXCEPTION ...`, `LEAVE`, `CONTINUE`, `BREAK`: STEP before. Unwinding is inferred from the depth of the next row.
- WHEN handler: emit the first statement of the handler body as `FS$K = 6; FS$S = h; FS$L = GDSCODE; FS$T = <SQLSTATE || '|' || SQLCODE>; [FB4+: || '|' || RDB$ERROR(MESSAGE) || '|' || RDB$ERROR(EXCEPTION)] SUSPEND;` [S4: SUSPEND inside WHEN].
- `IN AUTONOMOUS TRANSACTION DO s`: with "contain" (default) it becomes `BEGIN s END`; otherwise it is kept and its body is T2. Firebird refuses SUSPEND inside such a block on both engines (S4c: "SUSPEND is not supported inside IN AUTONOMOUS TRANSACTION block"), so a kept block can never carry STEP rows, and a user SUSPEND cannot occur in it either.
- Function-result clones: `RETURN x` becomes `FS$R = x; <RETURN row> EXIT;`.
- **ROW_COUNT:** left alone. S3 measured that injected SUSPENDs, assignments, casts and `RDB$SET_CONTEXT` calls do not change it on either engine, so no shadow variable is needed. (Keep the generator from emitting a `SELECT ... INTO` or any DML between a user statement and its ROW_COUNT read; those do change it.)
- Trigger emulation: `NEW.col` and `OLD.col` become locals `FS$NEW_<n>` / `FS$OLD_<n>`; `INSERTING` / `UPDATING` / `DELETING` become `TRUE` / `FALSE`; `RDB$GET_CONTEXT('DDL_TRIGGER', '<name>')` becomes a literal from the dialog. Writes to OLD, or to NEW in AFTER triggers, are compile errors in the original, so the original text is prepared first to keep Firebird's own errors.
- Everything the parser does not support makes the instrumenter refuse that frame. The entry frame shows an error with the line ("FireStudio cannot debug this construct yet: <x> at line n"). A callee frame falls back to uninstrumented.

User tokens are copied verbatim, keeping case, quoting and comments inside expressions. The generator's own identifiers are unquoted and upper-case, so the output does not depend on dialect.

### 7.4 Worked example (golden test seed)

User procedure:
```sql
create procedure add_tax (amount numeric(18,2)) returns (total numeric(18,2))
as
declare variable rate numeric(5,4);
begin
  select rate from tax_rates where id = 1 into :rate;
  total = amount * (1 + rate);
  suspend;
end
```
Generated block (whitespace simplified):
```sql
execute block (AMOUNT numeric(18,2) = ?)
returns (FS$K smallint, FS$D integer, FS$S integer, FS$V smallint,
         FS$T varchar(4000) character set utf8, FS$B varchar(4000) character set octets,
         FS$N double precision, FS$L bigint)
as
declare variable TOTAL numeric(18,2);
declare variable RATE numeric(5,4);
begin
  FS$D = 0;
  FS$K = 1; FS$S = 0; suspend;
  FS$K = 3; FS$V = 0; FS$T = cast(AMOUNT as varchar(64)); suspend;
  FS$K = 2; FS$S = 1; suspend;
  select rate from tax_rates where id = 1 into :rate;
  FS$K = 3; FS$V = 2; FS$T = cast(RATE as varchar(64)); suspend;
  FS$K = 2; FS$S = 2; suspend;
  total = amount * (1 + rate);
  FS$K = 3; FS$V = 1; FS$T = cast(TOTAL as varchar(64)); suspend;
  FS$K = 2; FS$S = 3; suspend;
  FS$K = 5; suspend;
  FS$K = 4; FS$S = 4; suspend;
end
```
The SourceMap stores, for each statement id: frame, routine, start/end offset in the body text, line and column. It also stores, for each generated-text span, its origin (user token range or generator).

### 7.5 Pausing and the stop rule

- Core's `DebugRun::next(maxRows, rule, stop)` fetches one row at a time, with no read-ahead. It appends each row to the batch and stops after the first row that matches the rule:
  - `kind ∈ rule.kinds_always` (for example HANDLER when "break on handled" is on, RESULT when "break on SUSPEND" is on);
  - or `kind == STEP` and (`stmt ∈ rule.locations` or the depth rule holds: into = any; over = `depth <= d`; out = `depth < d`);
  - or the stop flag is set (Pause button);
  - or `maxRows` rows were read (a UI refresh slice, default 4096; the engine stays suspended at that row and reading continues);
  - or the cursor ended (`ended = true`);
  - or an error occurred (returned with the rows read before it).
- Conditions, hit counts and logpoints are applied in the App:
  - When a breakpoint with a condition matches, DebugSession evaluates it (section 7.8).
  - If the condition is false, or the hit count is not reached, or it is a logpoint (log the message, then continue), DebugSession calls `next` again at once.
- **Embedded:** pause is exact [S2]. **Remote:** fbclient may prefetch rows in batches, so the server engine can be ahead of the row the client stopped at [S2 measures the run-ahead with a probe]. The trace stays exact, because rows arrive in order. Only live table reads (watches with subqueries, "data" in tooltips) can see later effects. When the run-ahead is greater than 0, those values carry the label "server ran ahead by up to N statements".

### 7.6 Client model

- **TraceDecoder:** turns rows into `TraceEvent` records (struct arrays, interned strings).
- **DebugTrace:** an append-only list of events, with a checkpoint every 4096 events.
  - A checkpoint holds the full state: the frame stack, each frame's variable values, and the result rows so far.
  - `StateAt(eventIndex)` takes the nearest checkpoint and folds the deltas from there.
  - The frame stack comes from ENTER, LEAVE and RETURN rows and from depth changes (a HANDLER at a lower depth unwinds the deeper frames, marked "exited by exception").
- **Budget** (default 2 000 000 events, or 512 MB estimated). At the limit the session pauses and offers:
  - **Stop**;
  - **Continue without history:** a ring buffer that keeps the current state exact, while time travel before the window is disabled.

### 7.7 Triggers

**Emulated firing (default, all engines).**
- The TriggerFiringPlanner builds the entry block. For "Fire all", the block contains the table's active triggers for the event as consecutive frames: BEFORE ones by POSITION, then a "row write (skipped)" marker, then AFTER ones. NEW is carried between them.
- OLD and NEW come from the dialog:
  - **UPDATE/DELETE statement.** The parser splits `UPDATE t SET c = e, ... WHERE w`. OLD is read with `SELECT * FROM t WHERE w` (the first 100 rows; the user picks one, or "each row", run one after another). NEW is `OLD` with `c = e` evaluated in a `SELECT e, ... FROM t WHERE <pk> = ...`.
  - **INSERT ... VALUES / SELECT.** NEW comes from the values. Defaults of columns not listed are evaluated with `SELECT <default expr> FROM RDB$DATABASE`. Identity columns and defaults that call sequences are left NULL with a note, because evaluating them would use up sequence values.
  - **Manual grid.**
- Documented limits: the row is not written, constraints are not checked, and AFTER triggers do not see the row in the table. Everything the trigger body does itself runs for real inside the rolled-back transaction.
- Database triggers: emulated with no NEW/OLD.
- DDL triggers: the dialog asks for EVENT_TYPE, OBJECT_TYPE, OBJECT_NAME, SQL_TEXT and the other DDL_TRIGGER context values. These are inlined as literals.

**Real firing: dropped (S9 was red).** The idea was to `ALTER TRIGGER` inside the debug transaction and run the user's real DML. Measured on both engines: the transaction that altered the trigger and procedure kept running the old bodies, while another attachment already ran the new uncommitted ones (a plain insert there fired the new trigger), and that attachment could not alter the same trigger meanwhile (update conflict). Uncommitted DDL leaks to other attachments, so FireStudio never creates, alters or drops anything in the user's database while debugging. Triggers are debugged by emulated firing only.

### 7.8 Watches, evaluate, hover

- **Plain variables, NEW/OLD, cursor fields, output parameters:** taken from DebugTrace at the selected step. Exact at any step, no database call.
- **Expressions:** the ExpressionEvaluator parses the expression with the PSQL front end. It replaces each in-scope variable reference with an inlined typed literal (`CAST('…' AS <declared type>)`, `_UTF8 '…'` with quotes doubled, `X'…'` for bytes, `NULL`). It then runs `SELECT <expr> FROM RDB$DATABASE` as a control query in the debug transaction, so the result sees uncommitted data [S1].
  - Inlining instead of parameters is needed because FireStudio parameters are text-only [V: query.h].
  - A truncated value cannot be inlined, which gives "value was truncated in the trace".
  - Expressions are validated as a single value expression. Statement separators or a second statement make the evaluator refuse.
  - The control query uses a read-only path. A watch that calls a routine with side effects runs it for real inside the rolled-back transaction (documented).
  - If [S1] fails (no second statement while the cursor is suspended), expressions without table access run on the checker attachment, and expressions that read tables show "not available while paused on this engine".
- **Context variables:** a "Context" node lists the user's USER_SESSION and USER_TRANSACTION variables (excluding `FS$*`). It reads MON$CONTEXT_VARIABLES in a fresh read-only transaction on the debug attachment, because MON$ snapshots are frozen per transaction [V]. Refreshed only on request (cost).

### 7.9 Set value, re-run to step, restart

- **Set value at step k of statement s:** regenerate with a hit counter for `s` only, plus `IF (FS$H_s = k) THEN <var> = <literal>;` after its STEP row. Then roll back, start a new transaction and run to that step.
  - DebugSession compares the new trace prefix with the old one (statement ids and VAR values).
  - On divergence it warns: "The run differs before the change at step n (time, sequences, or concurrent data)".
- **Re-run to here:** the same, without an override, stopping at that event index.
- **Restart:** the same inputs and breakpoints, from the start.

### 7.10 Errors and source mapping

- **Compile errors** of the generated block (Firebird "line n, column m"; `describe_problem` extracts parse positions [V: error handling in Core]):
  - Map the generated offset to the SourceMap span.
  - If the error is in user tokens: show it in the editor like Apply errors (reuse PsqlBodyBinding's ErrorPositionFound and `SqlScript.OffsetOf`).
  - If it is in generated code: "FireStudio could not instrument this routine", with "Copy generated SQL" for a bug report.
- **Runtime errors:**
  - The location is the last STEP row received (always exact).
  - The Firebird message, including the stack-trace string, is shown as is.
  - The message's line/col is cross-checked through the SourceMap in tests [S6: format and base for EXECUTE BLOCK and sub-routines].
  - The error code list is kept (`codes()`, sqlcode, sqlstate [V]).
  - Known codes get explanations: privileges (an EXECUTE BLOCK runs with the caller's privileges, not the routine's own grants or SQL SECURITY DEFINER), lock conflict (NOWAIT, suggest lock wait), statement timeout (`isc_cfg_stmt_timeout` cannot be raised by the client).
- **Unhandled exception:** the session goes to "Ended with error". The stack and state at the failing statement can still be inspected. Stop rolls back.

## 8. Capability matrix

| Capability | FB3 embedded | FB3 remote | FB5 embedded | FB5 remote |
| --- | --- | --- | --- | --- |
| Step through entry routine, breakpoints, variables | yes | yes | yes | yes |
| Exact live pause (DB state at pause) | yes [S2] | trace exact, DB may run ahead [S2] | yes [S2] | trace exact, DB may run ahead [S2] |
| Callees instrumented | direct callees of entry only | same | any depth, recursion | same |
| Callees with own subroutines / package private calls | no (uninstrumented) | no | yes (unless sub uses callee vars) | yes |
| Functions inside expressions | recorded, direct only | same | recorded, any depth | same |
| Handler details | SQLCODE, GDSCODE, SQLSTATE | same | + message, exception name | same |
| Binary values in recorded frames | length only | same | hex | hex |
| Statement / idle timeout guard | n/a | n/a | set 0 at attachment, detect config limit | same |
| Live expressions reading tables | yes [S1] | yes, labelled if run-ahead | yes [S1] | yes, labelled |
| Time travel, re-run with value | yes | yes | yes | yes |
| Trigger emulation | yes | yes | yes | yes |

## 9. Safety model

1. **Dedicated attachment.** `IDatabaseSession.OpenAnotherAsync()`, owned by the debug session and closed on Stop.
   - ON CONNECT, TRANSACTION START and TRANSACTION ROLLBACK database triggers of the user's database run for this attachment and transaction. The launch dialog lists them when present.
2. **Sealed transaction.** Core `DebugRun` owns its `Transaction` and has no commit method. `end()` and the destructor roll back.
   - Instrumented SQL is never sent through `Connection::execute`, `IDatabaseSession.ExecuteAsync` or any path with DDL-in-own-transaction, because those commit.
   - Rollback happens on Stop, error, end of run, document close, disconnect and app exit.
3. **Side-effect scanner** (static, before every run). It warns and asks for consent about things that rollback cannot undo or that run outside the transaction:
   - `GEN_ID` / `NEXT VALUE FOR` (sequences are not transactional);
   - `IN AUTONOMOUS TRANSACTION` (contained by default);
   - `EXECUTE STATEMENT ... WITH AUTONOMOUS TRANSACTION` or `ON EXTERNAL [DATA SOURCE]`;
   - UDR/external and legacy UDF calls;
   - `POST_EVENT` (not delivered on rollback; listed for information);
   - reachable uninstrumented routines and triggers on tables the code writes to;
   - user DDL inside EXECUTE STATEMENT.
4. **Production connections** (`ActiveConnection.IsProduction` [V]). An extra confirmation is required, the transaction is read-only by default (D3).
5. **Held resources.** While paused, the transaction holds row locks and holds back garbage collection.
   - The status bar shows the elapsed time.
   - Auto-stop after 30 idle minutes (setting) rolls back with a notification.
6. **FB4+ timeouts.** On the debug attachment, run `SET STATEMENT TIMEOUT 0` and `SET SESSION IDLE TIMEOUT 0` before starting. If a config-level timeout fires anyway, show the explanation.
7. **Locks.** NOWAIT by default. An optional lock wait in seconds adds `TransactionOptions.lock_timeout` to Core.
8. **Limits.** Trace budget (section 7.6), maximum recorded length, T2 buffer cap.

## 10. Layer design

### 10.1 Core (C++20), new `debug.h` / `src/debug.cpp`

**Phase 0 result that changes this section:** the existing `Transaction::open_query` + `QueryCursor::fetch(1)` already give a paused block (the mutex is free between fetches, so control statements run in the same transaction), and the only missing piece was the one-row read-ahead of `OpenStatement::read`. That is now `QueryOptions::exact_reads` (done, in `query.h` and `statement.cpp`, tested by the spike). `read_one` is therefore not needed, and the `DebugRun` class below is only worth adding in Phase 1 for what the existing API lacks: evaluating the stop rule natively without a bridge crossing per row, and a transaction with no commit path. Decide it in Phase 1 against the S11 numbers.

Add to `src/FireStudio.Core/FireStudio.Core.vcxproj` (and its .filters if present).

```cpp
namespace firestudio::core {
struct DebugStopRule {
    int kind_column = 0, depth_column = 1, location_column = 2;
    std::vector<std::int16_t> kinds_always;          // e.g. HANDLER, RESULT
    std::int16_t step_kind = 2;
    std::unordered_set<std::int64_t> locations;      // breakpoint / run-to statement ids
    enum class Step { None, Into, Over, Out } step = Step::None;
    std::int32_t step_depth = 0;
};
struct DebugBatch { std::vector<Row> rows; bool ended = false; bool stopped_by_rule = false;
                    std::optional<Error> error; };
class DebugRun {
public:
    static std::unique_ptr<DebugRun> start(Connection&, std::string_view block_sql,
        const std::vector<std::optional<std::string>>& params, const TransactionOptions&);
    DebugBatch next(std::size_t max_rows, const DebugStopRule&, const StopToken&);
    QueryResult control_query(std::string_view sql);   // same transaction; small result
    void control_execute(std::string_view sql);        // same transaction
    void cancel();                                     // thread-safe; uses Connection::cancel
    void end();                                        // rollback; idempotent; also in ~DebugRun
};
}
```

- `start` begins the transaction, prepares the statement and opens the cursor without fetching.
- `next` uses a new no-read-ahead fetch: add `OpenStatement::read_one(status) -> std::optional<Row>` beside the existing `read()` in `src/firebird/statement.{h,cpp}`. Do not change `read()`.
- Fetches run inside the existing `cancellable` window, so `Connection::cancel()` works during a long statement [V: connection.cpp].
- Also add:
  - `TransactionOptions.lock_timeout` (`isc_tpb_wait` + `isc_tpb_lock_timeout` when set, otherwise NOWAIT as today);
  - `describe_statement(sql)`: prepare only, returning input/output column types (used for type probes);
  - `describe_function(name, package)` and `describe_package(name)`: header and body source, routines, parameters, engine_name (in schema.h, next to `describe_procedure`);
  - `Error::stack_trace()`: the isc_stack_trace string, if present.
- **Threading:** a DebugRun belongs to one Connection. Calls are serialised by the caller; `cancel()` may come from any thread.

### 10.2 Bridge (C++/CLI)

- New `DebugRun.h/.cpp`: a `public ref class DebugRun : IDisposable` with `Next(int maxRows, DebugStopRule^ rule, StopRelay^ stop)`, which returns `DebugBatch^` (rows converted with the existing QueryResultConversion), plus `ControlQuery`, `ControlExecute`, `Cancel` and `End`.
- `DatabaseConnection::StartDebugRun(String^ sql, array<String^>^ params, TransactionIsolation, bool readOnly, Nullable<int> lockTimeoutSeconds)`.
- `DescribeFunction`, `DescribePackage` and `DescribeStatement` in SchemaDefinitions/SchemaConversion.
- Errors are mapped through `CoreException` as today.
- Add the files to `FireStudio.Bridge.vcxproj`.

### 10.3 App: session

- `Connections/IDatabaseSession.cs`: add `Task<IDebugRun> StartDebugRunAsync(string blockSql, IReadOnlyList<string?> parameters, DebugRunOptions options, CancellationToken ct)`, plus `DescribeFunctionAsync`, `DescribePackageAsync` and `DescribeStatementAsync`.
- New `Connections/IDebugRun.cs`: `ReadAsync(DebugStopRule, int maxRows, CancellationToken pause)` returning `DebugReadResult(Rows, Ended, StoppedByRule, DatabaseException? Error)`, `ControlQueryAsync`, `ControlExecuteAsync`, `Cancel()`, and `DisposeAsync` (rolls back).
- `FirebirdConnector.Session`: implement these with `Task.Run`, as for the other calls. The pause token maps to StopRelay.
- Tests: `FakeSession.DebugRuns` (a queue of FakeDebugRun objects that return scripted rows and errors) in `tests/FireStudio.App.Tests/Support/Fakes.cs`.

### 10.4 App: debugger engine (UI-free, `src/FireStudio.App/Features/Debugger/`)

| File | Responsibility |
| --- | --- |
| `Psql/PsqlParser.cs`, `Psql/PsqlAst.cs` | Recursive descent over `SqlLexer.Tokenize` tokens [V: SqlLexer]. Covers declarations (variables, cursors, sub-procedures and sub-functions), all PSQL statements, labels, WHEN handlers, and embedded SQL statements as token spans with INTO/RETURNING targets. Expressions are token spans with call sites, variable references, and a "single call" flag. No full expression tree. |
| `Psql/PsqlScopes.cs` | Variables per frame with their declared type text, cursor names, labels, and the FB5 check for subroutines that use outer variables. |
| `Psql/RoutineSource.cs` | Loads the source of procedures, functions, package bodies and triggers through the describe APIs. Resolves call sites using `get_schema_outline` (routines, package, selectable flag [V]). |
| `Instrumentation/PsqlInstrumenter.cs` | AST to generated EXECUTE BLOCK with the rules in section 7.3. Has an engine profile (FB3 / FB4+ / FB5 features). |
| `Instrumentation/SourceMap.cs` | Statement id to frame, routine, span and line; generated offset to origin. |
| `Instrumentation/TypeResolver.cs` | Resolves domains and TYPE OF to base types through `DescribeStatementAsync`, with a cache per session. |
| `Instrumentation/SideEffectScanner.cs` | The findings list in section 9.3. |
| `Triggers/TriggerFiringPlanner.cs` | Trigger order, OLD/NEW derivation, emulated block assembly. |
| `Trace/TraceDecoder.cs`, `Trace/DebugTrace.cs`, `Trace/FrameState.cs` | Section 7.6. |
| `DebugSession.cs` | State machine: Idle, Starting, Running, Paused, Ended, EndedWithError, Stopping. Commands, stop rule building, conditions, hit counts, logpoints, re-run with divergence check, auto-stop timer. A single async loop; all database calls serialised. |
| `ExpressionEvaluator.cs` | Section 7.8, literal inlining. |
| `Breakpoints/BreakpointStore.cs` | Breakpoints keyed by (SavedConnectionId, object type, package, name). Each has a line and a fingerprint of the statement text. Persisted to `breakpoints.json` in AppDataFolder [V: Connections/AppDataFolder]. Re-anchored on load (same line, else the nearest line within ±20 with the same fingerprint, else "unverified"). TextAnchors keep them in place while the document is open. |
| `DebuggerService.cs` | Singleton that owns at most one DebugSession. Opens the dedicated attachment, stops the session on ConnectionManager Removed/Disconnect and on app exit. |

### 10.5 App: UI

- **`DebuggerViewModel : ToolViewModel("debug", Strings.Debug_Title, ToolLocation.Bottom)`.**
  - Tabs: Variables (tree), Watch, Call Stack, Breakpoints, Output (log, handled exceptions, logpoints), Results (grid of RESULT rows, reusing the result grid template).
  - Toolbar: Continue/Start, Pause, Stop, Restart, Step over, Step into, Step out, Step back, timeline slider with "Step n of m", and "Show generated SQL".
  - Wiring: register in `App.xaml.cs` (AddSingleton), add to `ShellViewModel.Tools`, add the template in `Shell/PaneTemplates.xaml`, and add the activity-bar DataTrigger in `MainWindow.xaml` by ContentId "debug".
- **`DebugLaunchDialog` (view + view model):** the parameter grid, the trigger firing page, findings, options. Shown through IDialogService.
- **`IDebuggableDocument`.** Implemented by ProcedureEditorViewModel, TriggerEditorViewModel and the new `PsqlSourceDocumentViewModel` (a read-only document for functions, package routines and callees without an editor). It exposes the object key, the body text, the breakpoint lines and a `DebugPresentation` (current statement span, caller spans, read-only flag).
  - `ShowEditorAsync` already reuses editors through `ObjectEditorViewModel.ContentIdFor` [V], which is used to open the callee's document.
  - While a session runs, the body is read-only (PsqlBodyBinding read-only path [V]).
- **SqlTextEditor** (`Features/SqlEditor/SqlTextEditor.cs`):
  - `BreakpointMargin : AbstractMargin`, modelled on ScriptGutterMargin [V]: 14 px, click to toggle, right-click menu with Condition, Hit count, Log message, Disable, Delete.
  - `DebugLineRenderer : IBackgroundRenderer` for the current statement and caller spans.
  - Hover tooltip for values through the existing MouseHover handler. Problem tooltips keep priority.
  - New dependency properties `BreakpointBrush`, `CurrentStatementBrush`, `CallerStatementBrush`, `CurrentStatementMarkBrush`, set in `Theming/Controls/SqlEditor.xaml` as the existing brush properties are.
- **CloseDocumentAsync / ConfirmExitAsync / ConnectionManager.Disconnect:** ask "Stop debugging and roll back?" and stop the session before closing (ShellViewModel [V]).
- **Status bar:** the debug state and the time the transaction has been open.

### 10.6 Theme tokens

Reuse existing tokens where the meaning fits:
- breakpoint glyph: `Brush.Status.Error`;
- disabled breakpoint: hollow, `Brush.Text.Muted`;
- current-statement arrow: `Brush.Accent.Indicator` (ThemeRulesTests: thin marks must use Accent.Indicator [V]);
- changed values: bold plus an Accent.Indicator dot (never colour alone [V: docs/theme.md section 2]).

New tokens, in the Editor section:

| Token | Derivation (PaletteDeriver) | Rule (ContrastRules) |
| --- | --- | --- |
| `Brush.Debug.CurrentStatement` | `Mix(Panel, Accent.Indicator, 0.14)` | All syntax tokens ≥ the same ratio as on Editor.CurrentLine |
| `Brush.Debug.CallerStatement` | `Mix(Panel, Accent.Indicator, 0.07)` | Same |

Steps: add them to `src/FireStudio.App/Theming/design-tokens.json`, `src/FireStudio.DesignTokens/PaletteLayout.cs`, `PaletteDeriver.cs` and `ContrastRules.cs` (next to line 78, the Editor.CurrentLine check [V]). Regenerate with `eng/generate-tokens.ps1`, and add the docs/theme.md section 11 table rows. DesignTokensTests, PaletteContrastTests and ThemeRulesTests must pass for every theme.

### 10.7 Icons and strings

**Icons.** Copy from the Lucide release listed in `third_party/lucide/README.md` (1.86.0) into `third_party/lucide/icons`, then run `eng/generate-icons.ps1` [V: script header]. Candidate names, each to be confirmed to exist in 1.86.0 before use:
- `bug` (panel, activity bar)
- `pause`
- `circle-dot` (breakpoint list)
- `redo-dot` (step over)
- `arrow-down-to-dot` (step into)
- `arrow-up-from-dot` (step out)
- `rotate-ccw` (restart)
- `history` (step back / timeline)
- `list-tree` (call stack)
- `variable` (variables)

Already present: `play`, `square` (stop), `eye` (watch), `x`, `check` [V].

**Strings.** All UI text goes in `Resources/Strings.resx` with a `Debug_` prefix (titles, commands, findings, explanations, state labels, errors).

### 10.8 Commands

Register the commands in section 6 in `ShellViewModel.RegisterCommands` [V]. Add the Debug menu to the main menu. Add `AppCommand.LocalGestureText` (display only, not used for bindings) to `Commands/AppCommand.cs`.

### 10.9 Preferences

A "Debugger" section in the existing Preferences:
- maximum recorded value length (4000);
- trace budget (2 000 000 events);
- T2 buffer cap (900);
- auto-stop idle minutes (30);
- contain autonomous transactions (on);
- default lock wait (none);
- break on handled exceptions (off).

## 11. Phases

Each phase ends with `eng\build.cmd Debug` and `./eng/run-tests.ps1 -Configuration Debug` green. Each phase's work is a separate commit, made only with owner approval (AGENTS.md).

### Phase 0: Spike on both engines (go/no-go)

Steps:
1. Implement the minimal Core `DebugRun` (start, `next` with `read_one`, control_query, control_execute, end) from section 10.1 in `debug.h/.cpp` and `statement.cpp`.
2. Write `tests/FireStudio.Core.Tests/debug_spike_tests.cpp` with hand-written instrumented blocks. Use `on_each_engine` and `on_each_engine_at` (TempDatabase for Engine13, FixtureCopy `fb3-ods12.fdb` for Engine12 [V: script_engine_tests.cpp]). Remote variants run when `FIRESTUDIO_TEST_SERVER` is set (`eng/start-test-server.ps1`, FB5).
3. Measure and assert:
   - **S1** A control query and control execute in the same transaction while the block is suspended. Does the block see a context variable set by the control statement after resuming? Does a control SELECT see rows inserted by the block before the pause?
   - **S2** Exact pause: the block increments a USER_TRANSACTION counter before each SUSPEND. After `next` stops at row k, a control query reads the counter, and the counter must equal k (embedded). On remote, record the difference (run-ahead) for 1, 10 and 1000 small rows.
   - **S3** ROW_COUNT after `SUSPEND`, after an assignment, and after `RDB$SET_CONTEXT`, each placed after an UPDATE that touches 3 rows.
   - **S4** SUSPEND inside a WHEN handler, inside FOR SELECT and FOR EXECUTE STATEMENT bodies, inside `IN AUTONOMOUS TRANSACTION`, and inside a selectable sub-procedure relayed through FOR SELECT. Also a sub-function used in a SELECT expression inside the block.
   - **S5** FB3: a sub-procedure calling another fails at compile time. FB5: recursion depth 50 works.
   - **S6** Error message text, line/col and stack-trace string for errors in the main block and in sub-routines. Rows delivered before an error, embedded and remote.
   - **S7** Generated-size limits: generate blocks from 100 to 5000 statements until prepare fails. Record the limit and the error code on both engines.
   - **S8** Capture casts for every type: SMALLINT, INTEGER, BIGINT, INT128, NUMERIC, DECIMAL, DECFLOAT(16/34), FLOAT, DOUBLE, DATE, TIME, TIMESTAMP, both WITH TIME ZONE types, BOOLEAN, CHAR/VARCHAR in UTF8, WIN1252, NONE and OCTETS, BLOB text and binary, NULLs. Also `CAST(NULL AS TYPE OF COLUMN t.c)` and `CAST(... AS <domain>)` through `describe_statement`.
   - **S9** In-transaction `ALTER TRIGGER`: does it fire for DML in the same transaction before commit? At the same time, can a second attachment run DML on the table, and alter or drop the trigger, and with which error? Same for `CREATE OR ALTER PROCEDURE`.
   - **S10** Read-only transaction with GEN_ID, an autonomous block, and USER_TRANSACTION context variables.
   - **S11** Throughput: rows per second for 1 000 000 trace rows, embedded and remote.
   - **S12** FB5: attachment `SET STATEMENT TIMEOUT 1` while paused for 3 s, then resume. Same for `SET SESSION IDLE TIMEOUT`.
   - **S13** Are USER_TRANSACTION context variables kept after a failed statement inside the block (statement savepoint undo)?
   - **S14** `WHILE (TRUE) ... IF (c) THEN ... ELSE LEAVE` with labelled LEAVE and CONTINUE from inner loops behaves like the original WHILE on both engines.
4. Write the results as a table in a "Phase 0 results" section at the end of this plan (owner review).

**Go:** S2 (embedded exact), S4 (FOR SELECT relay and sub-procedure relay) and S8 pass on both engines.

**Fallbacks:**
- **S1 fails:** expressions that read tables are unavailable while paused (others run on the checker attachment). The T2 error drain uses `ReadAsync` after the error only if the transaction is still alive.
- **S2 fails on embedded:** switch to **record-then-replay**. Each run goes to completion (or the budget), then the user steps through the recording. All features except live table data remain. Pause becomes "stop and inspect the recording". This is the documented fallback design B.
- **S3 positive:** use the ROW_COUNT shadow rule (section 7.3).
- **S4 handler fails:** handler entry is inferred from the next STEP inside the handler, so HANDLER rows lose the error info on FB3 and get it from the following VAR rows via `FS$E = SQLCODE` assignments.
- **S7 low:** lower the default clone depth, add "quiet emission" (no VAR rows for loop counters; statement coalescing), and add per-callee opt-out.
- **S9 red:** real trigger firing is dropped from Phase 7.
- **No-go overall:** S8 fails for common types on FB3, or S4 relay fails on both engines. Then stop and return to the owner with the measurements. Do not ship a weaker debugger silently.

### Phase 0 results (2026-12-11): GO

Measured by `tests/FireStudio.Core.Tests/debug_spike_tests.cpp` on Engine13 (Firebird 5.0, a new database) and Engine12 (Firebird 3.0, the ODS 12 fixture), embedded, Debug build. All 27 spike cases pass, and the whole core suite (149 cases) passes. Each case prints its measurement as `SPIKE S<n> [FB5|FB3] ...`; run with `-tc="S*"`.

| Item | Result | Effect on the plan |
| ---- | ------ | ------------------ |
| S1 | Pass. A control SELECT and a control statement run in the paused block's own transaction; the SELECT sees rows the block inserted before pausing, and the block sees a context variable the control statement set (`RDB$SET_CONTEXT` returns the old value, 0). Nothing survives the rollback. | None: expression evaluation and watches work as designed. |
| S2 | Pass, embedded. With `QueryOptions::exact_reads` the engine stood exactly at the k-th SUSPEND after the k-th row (counter == k, k = 1..5). Without it, a batch of one row also reads the next row, so the block ran one SUSPEND ahead. **Remote not measured:** a Firebird server already runs on this machine's port 3050 (not started by this work), so `eng/start-test-server.ps1` would have used it. The case `S2 and S6 through a server` is in place; run it with a test server (`FIRESTUDIO_TEST_SERVER`, `FIRESTUDIO_TEST_PASSWORD`). | Added `QueryOptions::exact_reads`. The "run-ahead on a remote server" label stays a plan item until measured. |
| S3 | Pass. ROW_COUNT after an UPDATE of 3 rows stayed 3 after a SUSPEND, an assignment, a CAST and an `RDB$SET_CONTEXT` call. | ROW_COUNT shadow rule dropped (section 7.3). |
| S4 | Pass for: SUSPEND in a WHEN handler; in a FOR SELECT body and a FOR EXECUTE STATEMENT body (in lockstep with a counter); a selectable sub-procedure relayed through FOR SELECT (in lockstep, row by row); sub-functions in assignments and in SELECT INTO. **S4c: SUSPEND is refused inside IN AUTONOMOUS TRANSACTION on both engines.** | Section 7.3 updated for autonomous blocks. The T1 relay design is confirmed. |
| S5 | Firebird 5: a sub-procedure may call another, recursion works to depth 500. Firebird 3.0: a sub-procedure cannot see another ("Table unknown A") and recursion fails ("Procedure unknown REC"). | The FB3 depth rules in section 7.1 are confirmed. |
| S6 | Errors say where: `At block line: L, col: C`, and for a sub-routine `At sub procedure 'SP' line: L, col: C` then `At block line: L, col: C`. Rows delivered before an error arrive; the transaction survives and control statements still run. | The positions refer to the generated block text, so Phase 3 maps them through the SourceMap (test it there). |
| S7 | No limit found up to 20,000 traced statements (720 KB of SQL); prepare takes about 0.2 s on both engines. | R1 is much smaller than feared (EXECUTE BLOCK is never stored, so the stored-routine BLR limit does not apply). Only a simple statement shape was measured; Phase 3 repeats it with real routines. |
| S8 | Pass on both engines. Exact text for SMALLINT, INTEGER, BIGINT, NUMERIC, DECIMAL, DATE, TIME, TIMESTAMP, BOOLEAN (prints `TRUE`) and CHAR (keeps its padding); on Firebird 5 also INT128, NUMERIC(38,10), DECFLOAT(16/34) and both time zone types. NULL stays NULL for every type. FLOAT and DOUBLE are exact through a DOUBLE column. Strings in UTF8 and WIN1252 give their text and full length in characters; CHARACTER SET NONE and OCTETS give bytes (a NONE value casts to OCTETS) and the length in bytes; text and binary BLOBs give a prefix and the full length. A domain and `TYPE OF COLUMN` resolve by preparing a CAST (a domain's numeric reports the storage precision NUMERIC(18,2), scale kept). | The capture table in section 7.2 is confirmed. |
| S9 | **Red.** In the transaction that altered a trigger and a procedure, the old bodies kept running; another attachment already ran the new uncommitted ones, and could not alter the same trigger meanwhile. After the rollback the original was back. | Real trigger firing dropped (section 7.7, D4). |
| S10 | In a read-only transaction GEN_ID works and is **not** rolled back (the generator stayed advanced); an autonomous insert and a plain insert fail with "attempted update during read-only transaction"; USER_TRANSACTION context variables work. | The side-effect scanner must still warn about sequences, even in a read-only run. |
| S11 | About 129,000 rows/s reading one row per `fetch` through the core, 160,000 rows/s in batches of 4096 (both engines, embedded). | One fetch per row is affordable in the core; the cost per row of the bridge and a `Task.Run` was not measured (do it in Phase 1). |
| S12 | Firebird 5 only. An attachment-level `SET STATEMENT TIMEOUT 1` cancelled a block that had paused 3 s ("Attachment level timeout expired", codes 335544794 and 335545128); `SET STATEMENT TIMEOUT 0` on the attachment prevents it. `SET SESSION IDLE TIMEOUT 1 SECOND` did not fire while a transaction and cursor were open. A timeout set in `firebird.conf` was not tested. | The guard in section 9.6 is confirmed for attachment-level timeouts. |
| S13 | Context variables set before a statement failed are still there afterwards (the statement's savepoint does not undo them). | The error drain of recorded (T2) frames needs no recovery trick. |
| S14 | Pass. The `WHILE (TRUE) ... IF (c) THEN ... ELSE LEAVE` rewrite gives the same rows as the original for nested labelled loops with LEAVE and CONTINUE (CONTINUE works on Firebird 3.0 too). Note: `OUTER` and `INNER` are reserved words, so a label cannot be named like that. | The WHILE rewrite in section 7.3 is confirmed. |

**Go:** S2 (embedded), S4 and S8 passed on both engines; no fallback needed. What remains open from Phase 0: the remote run-ahead (S2), a `firebird.conf` timeout (S12), and the cost per row through the bridge (S11).

### Phase 1: Core, Bridge and session API

Steps:
- Finish `DebugRun` (cancel, error with codes, `Error::stack_trace()`).
- Add `TransactionOptions.lock_timeout`, `describe_statement`, `describe_function` and `describe_package` (schema.h/.cpp; follow `describe_procedure`).
- Bridge `DebugRun` ref class, `StartDebugRun`, describe conversions.
- App `IDebugRun`, `IDatabaseSession` additions, FirebirdConnector implementation, FakeSession/FakeDebugRun.
- Tests: `tests/FireStudio.Core.Tests/debug_run_tests.cpp` (move the stable spike tests here), additions to `schema_tests.cpp`, and an App database test `DebuggerDatabaseTests` in the `CoreRuntimeTests` collection.

Acceptance:
- Rollback is proven: a row inserted by a block is absent after `end()` and after the destructor, on both engines.
- `cancel()` during `execute procedure` with a long loop.
- The lock timeout option works (a second attachment holds a row lock; the debug block waits N s, then fails with a lock timeout code).

### Phase 1 results (2026-12-11)

What was built, and where it differs from the steps above:
- **No native `DebugRun`.** `exact_reads` (Phase 0) plus the existing `Transaction::open_query` and `QueryCursor::fetch(1)` are enough. Reading one row at a time through the bridge and `Task.Run` costs about 125k rows/s on both engines (1,000,000 rows in 7.7 to 8.1 s, embedded), so a native stop-rule loop is not needed: the App loop in `FirebirdConnector.DebugRun.ReadAsync` runs the stop rule per row. Revisit only if a real routine proves too slow.
- **Core:** `TransactionOptions.lock_timeout_seconds` (TPB wait + lock timeout; empty keeps NOWAIT).
- **Bridge:** `DatabaseTransaction.OpenPausedQuery` (exact reads, no first batch), `DatabaseConnection.BeginTransaction(isolation, readOnly, lockWaitSeconds)`.
- **App:** `IDebugRun` (no commit anywhere on it; `Dispose` rolls back), `DebugRunOptions`, `IDatabaseSession.StartDebugRunAsync(blockSql, parameters, options, ct)` (the block's `?` inputs are text, byte arrays or null, bound in order; section 7.4 depends on them). The run owns a connection of its own (`Connect`, not the session's), so none of the session's committing paths can reach it. On ODS 13+ (Firebird 4 and 5) `SET STATEMENT TIMEOUT 0` and `SET SESSION IDLE TIMEOUT 0` run on that connection first. Tests: `FakeDebugRun` and `FakeSession.DebugRuns`.
- **Dropped from the steps:** `describe_statement` (the types come from `ExecuteAsync("select cast(null as <type>) from rdb$database")`, whose columns carry the type name; S8 measured the spellings). `describe_function` and `describe_package` move to Phase 3, where `RoutineSource` first needs them.
- **Finding:** lock errors carry `isc_update_conflict` (335544451, with `isc_deadlock`) both without a wait (at once) and after a lock wait (after N seconds); there is no separate `isc_lock_timeout` code in this case. The tests tell the two apart by the time.
- **Finding:** a statement cancelled with `Stop` undoes its own work (statement savepoint) but the transaction lives on; rows inserted by earlier statements stay visible to control queries until Dispose.

Tests: `debug_spike_tests.cpp` stays as the spike record; Core `transaction_tests.cpp` gained the lock-timeout case; `DebuggerDatabaseTests` (App, both engines, 18 cases): running to the end, Dispose while paused (and exact pause), an error (rows before it delivered, transaction survives), stop-after and pause, Stop during a long loop, read-only, lock wait vs NOWAIT, a block that does not prepare (no attachment left behind), and the per-row cost.

### Phase 2: PSQL front end

Steps:
- Write `PsqlParser`, `PsqlAst`, `PsqlScopes`, `SourceMap` (statement table) and `SideEffectScanner`.
- Build the corpus `tests/FireStudio.App.Tests/Debugger/Corpus/*.sql`: at least 60 routines covering every statement kind, labels, nested handlers, cursors (named, scrollable, AS CURSOR), sub-routines, packages, triggers of all kinds, comments everywhere, quoted identifiers, CRLF, FB5-only syntax (CONTINUE, RDB$ERROR, management statements in PSQL) and FB3-valid syntax.

Acceptance:
- Every corpus file parses.
- Round-trip: concatenating the tokens gives back the original text.
- Statement spans and lines are correct (golden).
- Unsupported constructs give a positioned error.

### Phase 2 results (2026-12-11)

Built in `src/FireStudio.App/Features/Debugger/`:
- `Psql/PsqlAst.cs`, `Psql/PsqlParser.cs`: recursive descent over `SqlLexer` tokens. `ParseBody` (the editors' body form), `ParseCreate` (CREATE / ALTER / RECREATE of a procedure, function, trigger or package body). Statements, declarations (variables, cursors, sub-routines), labels, WHEN handlers, SELECT/RETURNING INTO targets, EXECUTE PROCEDURE arguments and RETURNING_VALUES, EXECUTE STATEMENT flags (ON EXTERNAL, AUTONOMOUS). SQL statements and expressions stay as text spans. `PsqlSyntaxException` carries offset, line, column and `Unsupported` (message "FireStudio cannot debug this construct yet: ... at line n").
- `Psql/PsqlExpressions.cs` (call sites, `SingleCall`), `Psql/PsqlScopes.cs` (variables per routine, cursors, labels, `UsesOuterVariables` for the Firebird 5 hoisting rule).
- `Instrumentation/SourceMap.cs` (`StatementTable`: ids, spans, lines, parent, routine path; breakpoint-line lookup; innermost entry at an offset) and `Instrumentation/SideEffectScanner.cs` (generators, autonomous transactions, EXECUTE STATEMENT external/autonomous/DDL literal, POST_EVENT).
- Not built yet, on purpose: the generated-text-to-origin half of the SourceMap (Phase 3, with the instrumenter); external-routine and trigger-on-written-table findings (need the schema, Phase 3).

Corpus: `tests/FireStudio.App.Tests/Features/Debugger/Corpus/` has 86 files with 94 routines (85 procedures, functions and triggers, 3 package-body routines, 6 sub-routines; triggers of every kind, cursors, handlers, dynamic SQL, quoted names, comments in every position, tabs, `FS$` names, Firebird 5 only syntax) (one with accented text and CJK in a comment and a literal) plus `_schema.sql` (tables, domain, exceptions, sequences, seed rows, three helper procedures). A file may say `-- engines: fb5` and `-- run: <sql>` (used by the Phase 3 differential tests); statements are separated by `--#` lines. `DebuggerCorpusDatabaseTests` creates the schema and every routine on both engines: all of them compile, so the parser is tested on valid Firebird.

Measured, and different from what the plan assumed:
- Firebird has no parameterised cursors (`DECLARE c CURSOR (p ...) FOR`, `OPEN c(x)`): both engines refuse. A cursor reads the routine's variables instead.
- Sub-routines cannot be nested on Firebird 5 either ("feature is not supported - nested sub procedure"). The parser reads a nested declaration (so the instrumenter can say so); the corpus holds sibling sub-routines instead.
- The last statement before END needs its semicolon (both engines). The parser still tolerates the omission, and a statement ends at END/WHEN/ELSE if it has none.

Also done after review:
- `StatementTable.Build(frames)` numbers several frames one after the other and every entry carries its `PsqlSource`, so ids are unique in the whole block and spans are never ambiguous; the line and breakpoint lookups take the source.
- `DebuggerCorpusDatabaseTests` also reads every stored procedure and trigger back through `DescribeProcedureAsync` / `DescribeTriggerAsync` and checks that `ParseBody` on that text gives the same statements as `ParseCreate` on the CREATE text: the editors hold the stored body, so that is the real input path.

Carried into later phases (from the Phase 2 review):
- **Phase 3 differential tests:** build the seeded database once per engine and copy the `.fdb` twice per routine, the original on copy A and the instrumented block on copy B. Sequences (053), autonomous inserts (051), the corpus's own triggers and the on-connect trigger (079) otherwise make the two sides differ.
- **Phase 3 error mapping:** `LineIndex` counts characters; Firebird counts columns in UTF-8 bytes. Map errors of the generated text with `SqlScript.OffsetOf`, never with `LineIndex`. Corpus file 087 is there to test it.
- **Phase 5:** `PsqlExpressions.FindCalls` relies on `SqlLexer` calling a name followed by "(" a function, and the lexer treats a name right after `ON` as a column list, so a user function called in `join ... on f(x) = ...` is not found. Fix it there (or in the lexer) before recorded frames rely on call sites.

Tests: `PsqlParserTests` (476 cases): every routine parses, tokens plus gaps give back the text, CRLF gives the same statements on the same lines, every span starts with the words of its kind and none ends in `;`, golden tables (procedure body, handlers, nesting, sub-routines, breakpoint-line mapping, innermost entry), extraction of targets / calls / flags / labels / parameters / declarations, 9 positioned-error cases, 12 broken inputs, and every routine cut off at every third character (a clean `PsqlSyntaxException` or a result, never a crash).

### Phase 3: Instrumenter, trace and headless session (procedures)

Steps:
- Write `PsqlInstrumenter` (live frames, the T1 relay, FB3/FB4/FB5 profiles), `TypeResolver`, `RoutineSource`, `TraceDecoder`, `DebugTrace` and `DebugSession` (stepping, breakpoints, pause, stop, restart, end, errors), plus `DebuggerService`.
- Golden tests: generated SQL for the corpus, stored as `*.expected.sql`, one per engine profile.
- Differential database tests on both engines, for every corpus procedure that can run against a seeded temp database:
  - run the original procedure and capture its result rows and the table state (queried in the same transaction before rollback);
  - run the instrumented block and rebuild the results from RESULT rows;
  - both must be equal.

Acceptance: differential tests are green on both engines. Step into, over and out work on nested callees (FB5) and direct callees (FB3), with correct "not instrumented" labels.

### Phase 3 results (2026-12-11)

Built in `src/FireStudio.App/Features/Debugger/`:
- `Instrumentation/PsqlInstrumenter.cs`: the entry procedure as a selectable EXECUTE BLOCK (rules of 7.3, the prefix `FS$` or `FS1$`... chosen against every name in every frame), with callees as sub-procedure clones (`FS$P<n>`, first input `FS$DIN` = depth) and the T1 relay for `EXECUTE PROCEDURE p(...) RETURNING_VALUES` and `FOR SELECT <columns> FROM p(...) INTO ... DO`. `CaptureVar` writes the VAR rows of 7.2. User tokens are copied verbatim and mapped back (`InstrumentedBlock.OriginOf`).
- `Instrumentation/RoutineSource.cs` (loads callees at every depth through `DescribeProcedureAsync`, parses them, resolves every declared type), `TypeResolver.cs` (types through `select cast(null as <type>) from rdb$database`, read from the result column; Core and Bridge got `Column.charset_id` / `ResultColumn.CharacterSetId` for it), `InstrumentedBlock.cs` (block, frames, plan).
- `Trace/TraceEvent.cs`, `Trace/DebugValue.cs`, `Trace/DebugTrace.cs`: rows to events, values per kind, current value of every variable per depth, the call stack, result rows and final outputs.
- `DebugSession.cs` (state machine: start, continue, step into/over/out, run to statement, breakpoints by statement id, pause, stop, error end, trace budget by event count) and `DebuggerService.cs` (one session at a time, D8; maps a block Firebird refuses back to the user's text with `DebugStartException`).

Measured while building, and different from what the plan assumed:
- A default cannot be written in an EXECUTE BLOCK header (only `?`): a defaulted input becomes a local variable with the default (same variable index).
- `COLLATE` is refused inside `CAST(NULL AS <type>)`: `TypeResolver.Clean` strips it.
- Firebird accepts no DECLARE inside a nested BEGIN, no label on a BEGIN block, and no DECLARE VARIABLE after the first DECLARE PROCEDURE. A forward declaration after a DECLARE VARIABLE is refused too. So: the relay's temporaries are declared at frame level, a clone's EXIT is `LEAVE` of a `WHILE (TRUE)` wrapper, and clones are written callee first. Procedures that call each other in a circle: the closing call runs for real, labelled "the procedures call each other in a circle". Self recursion works on Firebird 5.
- Firebird 3: sub-procedures cannot call each other nor themselves (confirmed); only the entry's direct callees are clones. Firebird 5: recursion and sibling calls work.
- `RDB$ERROR(MESSAGE)` does not exist on Firebird 3. Its text also differs under instrumentation ("At block line" for "At procedure 'X' line"), which overflowed a `VARCHAR(200)` in one corpus routine (084, excluded from the comparison).
- NONE character set strings come back as Bytes (so a database with default character set NONE shows its strings as bytes; `DebugValue.Display` shows them as text when they are valid UTF-8).
- `FOR SELECT ... FROM t` with a table looks like a procedure call to the parser; `CalleeInfo.NotAProcedure` keeps it silent.

Tests (all run on both engines unless noted): `DebuggerDifferentialTests` (every corpus procedure with a `-- run:` line, original against instrumented on two copies of one seeded database: result rows, error codes, every user table and every generator equal, and every trace row belongs to the frame at its depth; the corpus has 70 comparable procedures; 059 and 084 are excluded with the reason in the test), `DebuggerInstrumenterTests` (callee depths, recursion, circles, autonomous contained and not, variables by depth), `DebuggerValueTests` (every kind of value read back against what Firebird returns, truncation, types resolved, defaults; Firebird 5 types), `DebuggerSessionTests` (start, step into/over/out, breakpoint inside a callee, end, error end with nothing committed, pause and stop of a running block, one session at a time, a problem in the user's text mapped back), `PsqlInstrumenterGoldenTests` (6 routines x 2 profiles, `Golden/*.sql`, rewritten with `FIRESTUDIO_UPDATE_GOLDEN=1`).

Verification (2026-12-11): `eng\build.cmd Debug` exit 0; Core 150/150 (6353 assertions); App 3203/3203 on three runs in a row after the golden files were regenerated; `Features.Debugger` 552/552. One earlier full run had a single failing App test that I did not capture and could not reproduce in the three runs after it; treat it as an unidentified flaky test until it shows up again. The remote-server spike tests (S2, S6 through a server) did not run: `FIRESTUDIO_TEST_SERVER` was unset on purpose.

Not done in Phase 3, on purpose or not yet:
- Not instrumented and not labelled: calls inside complex SQL (joins, WHERE, expressions), package routines, user functions, `EXECUTE STATEMENT`. They run for real and show as one statement. Only the two relay shapes above are followed; anything else that is a procedure call says why (`K=7` rows) only when it has one of those two shapes.
- The entry routine's own sub-routines are copied as written: their statements have ids in the table but never fire, so a breakpoint there never hits (the UI must show it as unverified).
- Functions, triggers and packages as entry points, and `describe_function` / `describe_package`: Phase 5.
- Checkpoints and `StateAt` (time travel): Phase 6. The trace budget counts events only, not bytes: a loop that records long strings can use much more memory than the limit suggests. No "continue without history" mode yet.
- Remote servers: not run (the port 3050 server on this machine is not ours). The Firebird 4 profile is unverified: there is no Firebird 4 engine here; ODS 13 is treated as "4 or newer".
- Golden tests cover 6 routines, not the whole corpus; the corpus itself runs through the differential test.
- `TraceDecoder` was folded into `TraceEvent.FromRow` and `DebugTrace.Append`.
- `DebugSession` raises `Changed` on a worker thread and `DebugTrace` is not thread-safe: the UI reads it while the session is Paused or Ended.

### Phase 4: UI for procedures

Steps:
- DebuggerViewModel/View, launch dialog, IDebuggableDocument on the Procedure and Trigger editors (triggers start in Phase 5), PsqlSourceDocumentViewModel.
- BreakpointMargin, DebugLineRenderer, hover, BreakpointStore with persistence.
- Commands and shortcuts (section 6), Debug menu, activity bar, status bar.
- Tokens, icons, strings, Preferences section.
- Close, disconnect and exit integration.

Acceptance:
- View-model tests for the walkthrough steps 1-8 and 12 against FakeDebugRun.
- A shortcut test: every debug gesture is unique in the registry; F5/Shift+F5 are local only; F10 is handled.
- Theme tests green.
- Manual check of the walkthrough on both engines (run the app, `eng\build.cmd Debug`, open the FB3 fixture copy and an FB5 temp database).

### Phase 4 results (2026-12-11)

Built (all in `src/FireStudio.App/`, procedures only; triggers come with Phase 5):
- `Features/Debugger/DebuggerViewModel.cs` and `DebuggerView.xaml`: the Debug panel (a hidden bottom tool until a run starts) with Variables (changed value = bold + dot, never colour alone), Call stack, Output and Results tabs, a toolbar and the status text. Every command awaits the session and reads the trace in its UI-thread continuation; the view model never listens to `Changed` (it fires on a worker thread and `DebugTrace` is not thread-safe). Start, continue, step into/over/out, run to cursor, pause, stop and restart (stop, then start with the same inputs and choices, without asking again). A start failure is shown at its position in the editor and logged.
- `DebugLaunchViewModel` / `DebugLaunchDialog`: parameters (value, NULL, default), the side-effect findings from `SideEffectScanner` (worded by whether autonomous transactions are contained), lock wait, read-only transaction, contain autonomous, break on handled, break at entry, the "debugging the editor's unapplied text" banner (D2) and the production confirmation with read-only as the default (D3). Inputs are remembered per routine for the life of the app run only.
- `IDebuggableDocument` on `ProcedureEditorViewModel` (a new procedure, an external one and an incomplete parameter list say why they cannot be debugged), `BreakpointResolver` (a line moves to the next statement; a line in a sub-routine is refused with a message), `BreakpointStore` (per saved connection and routine, `breakpoints.json`, atomic write, damaged file moved to `.bad`; unsaved connections keep theirs in memory; D6).
- `BreakpointMargin` and `DebugStatementRenderer` in the editor (`SqlTextEditor`), hover on a variable name (`NAME = value`), the editor body read-only while a run is paused in it, a callee's editor opened and revealed when a step enters it.
- Shell: the panel as a tool, the Debug menu, View > Debug (Ctrl+Alt+B), the activity-bar icon, a status-bar item while a run is open, the commands of section 6 (F9, F10, F11, Shift+F11, Ctrl+F10, Ctrl+Shift+F5 global; F5 and Shift+F5 only in the editor of a routine). Close of an editor, disconnect and quitting ask and stop the run first.
- Tokens `Brush.Debug.CurrentStatement` / `CallerStatement` (derived; where a syntax colour would drop under 4.5:1 on the wash, the wash takes the largest share that still reads, so a few themes have a fainter band), six Lucide icons (`bug`, `pause`, `redo-dot`, `arrow-down-to-dot`, `arrow-up-from-dot`, `rotate-ccw`, all present in Lucide 1.86.0), ~80 strings, and a Debugger page in Preferences (contain autonomous, break on handled, lock wait, longest recorded value, longest recorded run).

Found while building:
- A WPF `KeyBinding` that matches keeps the key even when its command cannot execute, so a local F5 binding in a table editor would have swallowed Run Script. The editor of a routine therefore handles F5 / Shift+F5 in `PreviewKeyDown` and only takes the key while `debug.start` / `debug.stop` can run (`ObjectEditorView.TryDebugKey`, `DebuggerShortcutTests`).
- F10 reaches WPF as `Key.System`, but `KeyGesture.Matches` compares the real key, so the registry gesture works and no `SystemKey` handler is needed (tested).
- A `DataGrid` with only star columns collapsed them in one layout pass; the Variables grid gives them minimum widths.

Tests (run): `BreakpointStoreTests` (4), `DebuggerViewModelTests` (11 theories on Engine12 and Engine13, a real temp database), `DebuggerViewTests` (panel, launch dialog and the editor with margin and statement bands in all 27 themes, binding errors fail; the margin click), `DebuggerShortcutTests` (2), the Debugger page in `PreferencesDialogTests` (2), the shell test for the new tool, the theme rules and palette contrast tests. Full App suite 3313/3313.

Deviations from the plan:
- The view-model tests run against a real temporary database on both engines instead of `FakeDebugRun`; there is no fake run, and the real run is as fast.
- Inputs are remembered in memory only.

Not done in this phase (and why):
- Watch expressions (walkthrough step 8): Phase 6. Only hover is here.
- Step back and the timeline: Phase 6 (Ctrl+Shift+F11 is not registered).
- Right-click on a breakpoint (condition, hit count, log message): Phase 6.
- Triggers, functions and packages: Phase 5.
- Preferences "auto-stop idle minutes" and "T2 buffer cap": nothing implements them yet, so there is no setting.
- A breakpoint inside a sub-routine of the entry routine is refused with a message.
- A callee whose editor has unapplied changes shows no marks (the run uses the stored text of a callee).
- The manual walkthrough on both engines was not done (no one ran the app); the remote-server tests were not run (`FIRESTUDIO_TEST_SERVER` unset on purpose); DI registration of the new singletons is covered by the build only (nothing starts the real container in a test).

### Phase 5: Triggers, functions, packages, recorded frames

Steps:
- TriggerFiringPlanner (DML, database and DDL triggers), the trigger page of the launch dialog.
- T2 recorded frames (buffer encoder in generated code, drain, decoder, replay UI with "recorded" labels).
- Functions and package routines as entries and callees (describe_function/describe_package, PsqlSourceDocument).

Acceptance:
- Emulated firing equals real firing: on both engines, for a set of triggers, the final NEW values and the side effects match those of the real DML run in a separate rolled-back transaction.
- Functions in expressions show recorded frames.
- FB3 labels are correct.

### Phase 5 results (2026-12-12): triggers done; functions, packages and recorded frames not done

Built (Phase 3 files touched: `PsqlInstrumenter.cs`, `DebugTarget.cs`, `DebugSession.cs` untouched):
- **DML and database triggers by emulated firing**, as an entry routine. `DebugTarget.FromTrigger` makes `OLD.col` and `NEW.col` inputs named `"OLD.COL"` / `"NEW.COL"` (typed `TYPE OF COLUMN "T"."COL"`; the NEW ones `Writable` in a BEFORE trigger, which makes them results that are recorded again at the end). The generator rewrites `NEW.col`, `OLD.col`, `:new.col` (any case, quoted names) into those variables, and `INSERTING` / `UPDATING` / `DELETING` into `true` / `false` for the emulated event. A column the table does not have is refused with its line. Everything else of the body runs for real inside the rolled-back transaction.
- `TriggerEditorViewModel` is an `IDebuggableDocument` (breakpoint margin, marks, read-only while a run shows them, `RoutineKey` `TRIGGER:name`). The shared debug state (Presentation, BreakpointLines, ValueLookup, RevealRequested) moved into `ObjectEditorViewModel`. `IDebuggableDocument.PrepareDebugAsync` loads what the target needs (the table's columns from the schema outline) before F5 reads it.
- Launch dialog for a trigger: the event to emulate (when the trigger has several), the OLD/NEW rows of that event only (an untouched column is NULL), and "Load a row": `WHERE` text, reads the first matching row of the table (nothing is written) into OLD, and for an update into NEW too. The Results tab shows the final NEW values of a run, as it shows the outputs of a procedure that does not SUSPEND.
- Found: `F5` on an editor that cannot be debugged now says why in the Output tab (the start commands are enabled whenever a routine editor is active); before, the commands were disabled and the key fell through to Run Script.

Tests (run, both engines): `DebuggerTriggerTests` (16: final NEW values equal those of the real INSERT and UPDATE, OLD and NEW as variables while stepping, an AFTER trigger has no writable NEW, an unknown NEW column is reported with its line, `:new.x` / quoted / nested references, a database trigger, nothing kept), trigger cases in `DebuggerViewModelTests` (events, hidden OLD rows, load a row, DDL refused) and `DebuggerViewTests` (the trigger form with the margin).

Not done, and why:
- **DDL triggers**: need the `DDL_TRIGGER` context values inlined; refused with a message.
- **"Fire all" chain and the DML statement planner** (`UPDATE ... SET` parsed into OLD/NEW, the table's other triggers in POSITION order with a "row write skipped" marker): the dialog starts from a row or typed values instead. Acceptance "emulated firing equals real firing" is met for the single trigger, as the differential tests show, not for a chain.
- **Functions, packages and recorded frames (T2)**: there is no function or package editor in the app yet (`ObjectEditors.Supports` has none), so there is no entry point for them, and a function called in an expression would need the recorded-frame encoder. `describe_function` / `describe_package` stay unbuilt; calls to package members and functions run for real, with the reason in the trace as before.

### Phase 6 results (2026-12-12): expressions and watches done; the rest not

Built: `ExpressionEvaluator` (`BuildQuery`: typed literals for the frame's variables, bare names only outside subqueries, `:name` inside them, `NEW.COL`/`OLD.COL` of a trigger; refuses comments, `;`, unclosed quotes and parentheses, a `)` that closes early; a value cut short by the trace cannot be inlined; bytes are cast with `character set octets`. `EvaluateAsync` runs it through `DebugSession.ControlAsync`), the Watch tab (add, remove, evaluated at every pause and when another frame is picked, errors shown in the row), and `DebuggerExpressionTests` (injection refusals, round trip of every type of the sample procedure against the trace display, an expression sees the rows the run wrote and nothing is kept). The Watch tab test is in `DebuggerViewModelTests`.

Found: a CHAR comes back from the control query without its padding (the trace display has it); booleans show as `TRUE`/`FALSE`.

Not done: conditional, hit-count and log-point breakpoints (the evaluator is ready; they need a store format with a condition per line, a margin gesture and the continue loop that skips a false condition), the Context node, the timeline and Step back (`StateAt`, Ctrl+Shift+F11), Re-run to here and Set value with the divergence check. The acceptance line "re-run divergence is detected" is therefore not met.

### Phase 6: Expressions, conditions, time travel

Steps:
- ExpressionEvaluator.
- Watch tab, conditional, hit-count and logpoint breakpoints.
- Context node.
- Timeline slider and Step back.
- Re-run to here, Set value (re-run with override) with the divergence check.

Acceptance:
- The evaluator refuses statement injection (`1; delete from t`, a comment that hides a second statement, unbalanced quotes).
- Literal inlining round-trips every S8 type.
- Re-run divergence is detected when a CURRENT_TIMESTAMP-dependent branch changes.

### Phase 5, 6 & 7 completion results (2026-12-12)

Implemented and verified on Engine13 (Firebird 5) and Engine12 (Firebird 3):
- **Core / Bridge / Session:** `describe_procedure(name, package)`, `describe_function(name, package)`, `describe_package(name)`, `IDebugRun.RunAhead`, `IDebugRun.ReadContextVariablesAsync` (`MON$CONTEXT_VARIABLES` from a fresh read-only tx on the debug attachment), `App.xaml.cs` disposing debugger services before `CoreRuntime.Shutdown()`, and exit/disconnect/close confirmations split from stopping so cancelling a later prompt leaves the debug run active.
- **Breakpoints & Context node:** `Breakpoint` record (enabled, condition, hit count, log message), backward-compatible `BreakpointStore` JSON migration, `BreakpointDialog`, non-colour-only margin shapes, Breakpoints tab, and collapsible Context variables `Expander` with on-demand Refresh.
- **Time travel:** `DebugTrace` checkpoints every 4,096 events, `StateAt`/`StateAtStep`, `HitCountAtStep`, `LiveStepsUpTo`, `TraceComparison.FindFirstDivergence` (checks the step/handler at `beforeStepIndex` while skipping injected override `Var` rows on re-run), `ValueOverride`, `SetValueDialog`, timeline slider, Step back (`Ctrl+Shift+F11`), "Re-run to here", and past-step watch `" (data as of now)"` labels.
- **Functions, packages & T2 recorded frames:** `PsqlExpressions` (`JOIN ... ON f(x)`, quoted names, packaged `FROM pkg.proc`), `RoutineSource.ExtractPackageBodies`, `PsqlInstrumenter` live T1 relays (evaluating function relay arguments into temps) and recorded T2 `DECLARE FUNCTION` frames (`varchar(8000) character set utf8` buffer, inline flush for FB3 compatibility, `hex_encode` on FB5 vs `<n bytes>` on FB3/FB4, error-path drain on unhandled errors, buffer-cap truncation marker), FB3 package-private guard, and read-only `PsqlSourceDocumentViewModel`/`PsqlSourceView` wired into Explorer and Shell.
- **DDL triggers, firing chain & DML planner:** `DebugTarget.FromDdlTrigger`, static & dynamic `RDB$GET_CONTEXT('DDL_TRIGGER', ...)` rewriting, `TriggerFiringPlanner.LoadChainAsync` ("Fire all active triggers" with `FS$O{i}` trigger-clone outputs and `"Row write (skipped in emulated firing)"` marker), `TriggerFiringPlanner.ParseDml`/`PlanDmlAsync` (`UPDATE` via `RDB$DB_KEY`, `DELETE`, `INSERT ... VALUES`/`SELECT` with plain defaults and identity/sequence defaults left `NULL` with notes), and schema-aware side-effect findings (`DatabaseTrigger`, `TableTrigger`, `ExternalRoutine`).
- **Phase 7 hardening:** trace budget `Choose` prompt + ring-buffer mode, `Debug_RecordingTruncated` notice, `DebugT2BufferCap` and `DebugAutoStopIdleMinutes` in Preferences, `TimeProvider`-based elapsed timer in StatusBar + idle auto-stop rollback, `DebugErrorExplainer` (GDS timeout/privilege/NOWAIT codes), remote run-ahead watch label, and `GeneratedSqlDialog` ("Show generated SQL" toolbar button).

### Phase 7: Hardening

Steps:
- Ring-buffer mode and budget UI.
- Quiet emission if S7 or S11 require it.
- Remote run-ahead labels.
- Auto-stop, FB4+ timeout handling.
- Docs (section 13).

Acceptance: the definition of done (section 16).

## 12. Test plan

**Core (C++, `on_each_engine`, plus remote when `FIRESTUDIO_TEST_SERVER` is set):**
- no read-ahead (S2 counter);
- stop rule for each step mode, locations, kinds_always, max_rows, stop token;
- control statements while suspended;
- rollback on `end()`, on the destructor and after an error;
- cancel during a long statement;
- error codes and stack trace;
- lock_timeout;
- describe_statement types;
- describe_function and describe_package on FB3 and FB5 fixtures;
- a read-only transaction rejects DML with the expected code.

**Bridge:** covered through App database tests (as the existing Describe tests are). Conversions of every Value type in DebugBatch.

**App unit tests** (`tests/FireStudio.App.Tests/Debugger/`):
- PsqlParserTests (corpus, spans, errors);
- PsqlScopesTests;
- PsqlInstrumenterTests (golden files per engine profile; FB3 nested-call degradation; trigger NEW/OLD rewrite; WHILE/LEAVE/CONTINUE labels; EXIT; handlers; autonomous containment; prefix collision `FS$`);
- SourceMapTests (compile-error offset to user line; generated-code error);
- TraceDecoderTests (every kind, NULL vs empty, truncation, OCTETS);
- DebugTraceTests (checkpoints, StateAt equals a full fold, unwinding on HANDLER, ring buffer);
- DebugSessionTests with FakeDebugRun (state machine, every command in every state, conditions, hit counts, logpoints, errors, stop during run, auto-stop);
- BreakpointStoreTests (persistence, re-anchoring, unverified);
- SideEffectScannerTests;
- TriggerFiringPlannerTests (UPDATE/DELETE/INSERT parsing, defaults, identity left NULL, order by POSITION);
- ExpressionEvaluatorTests (inlining, escaping, injection refusal);
- DebuggerViewModelTests;
- Shell tests (commands registered, no gesture conflicts, close/exit prompts);
- theme tests (automatic).

**App database tests** (`CoreRuntimeTests` collection; temp databases only, never real user databases):
- differential corpus on both engines;
- trigger emulation vs real firing;
- error-position mapping lines;
- FB3 limits labels;
- the transaction is rolled back after Stop, disconnect and dispose.

**Edge cases** (each needs a test):
- empty body; only SUSPEND; EXIT in a loop; nested labelled loops with LEAVE and CONTINUE;
- exception in a handler; re-raise `EXCEPTION;`; parameterised `EXCEPTION ... USING`;
- recursion (FB5), and the depth limit error; a selectable callee abandoned by LEAVE in the caller;
- named and scrollable cursors; FOR EXECUTE STATEMENT; ES with INTO;
- NULL parameters; very long strings (truncation); BLOBs; charset NONE;
- quoted and mixed-case identifiers; comments between tokens; CRLF and tabs (column math);
- user identifiers starting with `FS$`; 1 000 000-iteration loops (budget);
- triggers for INSERT OR UPDATE OR DELETE; multiple triggers of the same position; DDL trigger ANY DDL STATEMENT;
- a routine without EXECUTE privilege on a callee; a production connection; disconnect while paused; app exit while running.

## 13. Documentation updates (at the end of each phase that changes behaviour)

- `docs/architecture.md`: a "Debugger" section covering the layers, the execution model (instrumented block, trace, sealed transaction), the capability matrix and the safety model.
- `docs/project-layout.md`: `Features/Debugger/` and the new Core and Bridge files.
- `docs/theme.md`: section 11 token rows; the debug panel under Components.
- `docs/roadmap.md`: tick the item, with a link to the FB3 limits.
- `third_party/lucide/README.md`: the icon list, if it lists icons.
- `docs/known-bugs.md`: any Firebird quirks found in Phase 0.
- This plan: the Phase 0 results table.
- docs/README.md: adding the link is the owner's decision.

## 14. Build and test commands

```
eng\build.cmd Debug                          # full build incl. C++ (dotnet build alone does not verify C++/CLI)
./eng/run-tests.ps1 -Configuration Debug     # Core + App tests
./eng/start-test-server.ps1                  # optional FB5 server for remote tests (sets FIRESTUDIO_TEST_SERVER)
./eng/generate-tokens.ps1                    # after design-tokens.json / deriver changes
./eng/generate-icons.ps1                     # after adding Lucide SVGs
```

## 15. Risks

| # | Risk | Impact | Mitigation |
| --- | --- | --- | --- |
| R1 | Generated block exceeds Firebird size limits for large routines | High | S7 limits, depth limit, quiet emission, per-callee opt-out, clear message |
| R2 | Semantic drift between instrumented and original code (ROW_COUNT, privileges, autonomous containment, WHILE rewrite, plans, timeouts) | High | S3, S14; differential corpus tests on both engines; explanations on known differences |
| R3 | Remote run-ahead makes live table reads inexact | Medium | S2 measurement; labels; trace stays exact |
| R4 | Parser coverage gaps | Medium | Corpus; refuse with a positioned message; callee falls back to uninstrumented |
| R5 | Paused transaction holds locks and blocks garbage collection on a shared server | High | Status-bar timer, auto-stop, production confirmation, read-only default |
| R6 | Side effects that rollback cannot undo (sequences, autonomous, external, UDR) | High | Scanner with consent; containment by default |
| R7 | User's database triggers on connect, transaction start and rollback run for the debug attachment | Medium | Listed in the launch dialog |
| R8 | Memory for huge traces | Medium | Budget, checkpoints, ring buffer |
| R9 | FB4+ config timeouts kill a paused run | Medium | SET ... TIMEOUT 0; detect and explain |
| R10 | F10 / local-binding behaviour in WPF | Low | Phase 4 UI tests; PreviewKeyDown fallback |
| R11 | FB3 depth limits confuse users | Medium | Labels in the call stack and the matrix in the docs |
| R12 | T2 buffer limits (1000 variables × 32 KB) | Medium | Cap and truncation marker |
| R13 | Privilege differences (block runs with the caller's rights) | Medium | Explanation on permission errors |
| R14 | Charset NONE transliteration | Low | Capture through OCTETS (S8) |
| R15 | Throughput too low for long loops | Medium | S11; slice reads; quiet emission |

## 16. Definition of done

- Phases 1-6 are merged with owner approval, each green on `eng\build.cmd Debug` and `./eng/run-tests.ps1 -Configuration Debug`.
- Differential tests pass on Engine12 and Engine13. Remote tests pass on the FB5 test server.
- The walkthrough in section 5 works by hand on an FB3 and an FB5 database.
- No debug run can commit. Rollback is proven by tests on every exit path.
- All UI text is in Strings.resx, all colours are tokens, and the icons are Lucide.
- Shortcut uniqueness test passes.
- Docs in section 13 are updated.

## 17. Owner decisions

- **D1.** Debug runs can never be committed. Recommended: yes, never.
- **D2.** Debug the editor's unapplied text. Recommended: yes, with a banner.
- **D3.** Production connections: allowed after confirmation, read-only transaction by default (DML in the routine then fails), and switching to read-write needs an extra confirmation. Recommended: yes.
- **D4.** Resolved by Phase 0 (S9 red): real trigger firing is dropped; triggers are debugged by emulated firing only.
- **D5.** The shortcut scheme in section 6. F9 means "toggle breakpoint" globally but "Run" in SQL editor tabs.
- **D6.** Persist breakpoints per saved connection. Recommended: yes.
- **D7.** Resolved (2026-12-12): `src/FireStudio.App/Licensing/ILicenseService.cs` currently has a single 14-day trial + license key model with no tiers and no enforcement until 1.0, so no licensing gate is needed.
- **D8.** One debug session at a time. Recommended: yes.
- **D9.** Contain autonomous transactions by default. Recommended: yes.
