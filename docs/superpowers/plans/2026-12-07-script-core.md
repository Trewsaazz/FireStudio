# Script Executive, Milestone 1 (Core) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** What the script runner needs from the layers below the app: Firebird's error codes and statement type reach C#, a statement in an explicit transaction can have its DDL committed on its own (isql's AUTODDL), a database can be created from the app with its own default character set, and the engine behaviour the runner relies on is measured on both bundled engines.

**Architecture:** `Error` carries the status vector's GDS codes, SQLCODE and SQLSTATE; `QueryResult` carries the statement type; `QueryOptions::ddl_in_own_transaction` makes `Transaction::open_query` run a statement that prepares as DDL in a transaction of its own that commits at once. `OpenStatement` is split into prepare (constructor) and `start(transaction)` so the choice is made between the two, in the same call. The bridge and the app's session layer pass these through; `IDatabaseConnector` gains `CreateDatabaseAsync`.

**Tech Stack:** C++20 + Firebird OO API (core, doctest), C++/CLI (bridge), C# (app, xUnit v3).

**Spec:** `docs/superpowers/specs/2026-12-07-script-executive-design.md`

## Global Constraints

- Branch `feature/script-core`; one commit per task, message `Layer: summary`; no AI co-author trailer (AGENTS.md).
- `StatementType` has `Other` first in the core enum and in the bridge's mirror (`ResultStatementType`), so a default-made result says Other; the bridge casts by value, so the order is identical.
- SQLCODE: the `isc_sqlerr` argument when the status has one, otherwise fbclient's `isc_sqlcode`. SQLSTATE: the status's `isc_arg_sql_state` when present, otherwise fbclient's `fb_sqlstate`. Both functions are looked up once when the client loads; missing ones leave 0 / "".
- A DDL statement for `ddl_in_own_transaction`: Firebird's `isc_info_sql_stmt_ddl` or `isc_info_sql_stmt_set_generator`.
- Build `eng\build.cmd Debug`, test `./eng/run-tests.ps1 -Configuration Debug`.

## Review Focus

1. **AUTODDL leaves the explicit transaction untouched:** a DDL statement run with the option commits on its own, the transaction's earlier DML stays uncommitted and can still be rolled back. Pinned in Task 2.
2. **A failing DDL statement with the option:** its own transaction rolls back, the explicit one stays usable. Pinned in Task 2.
3. **Cancel during an AUTODDL statement:** throws Cancelled, nothing committed, the explicit transaction stays. Pinned in Task 2.
4. **Error codes survive every layer:** a CoreException in C# has the same codes the core saw. Pinned in Tasks 1 and 4.
5. **Engine differences** between Engine13 and Engine12 are pinned per engine, not averaged. Task 3.

---

### Task 1: Core — error codes, SQLCODE and SQLSTATE on `Error`

**Files:**
- Modify: `src/FireStudio.Core/include/firestudio/core/error.h`
- Modify: `src/FireStudio.Core/src/firebird/client.h`, `client.cpp` (`Client` keeps the two optional entry points; `throw_error` fills the fields)
- Test: `tests/FireStudio.Core.Tests/error_tests.cpp`

**Interfaces — produces:**
```cpp
class Error : public std::runtime_error {
public:
    Error(ErrorKind kind, const std::string& message);
    Error(ErrorKind kind, const std::string& message, std::vector<std::int64_t> codes, int sqlcode, std::string sqlstate);
    ErrorKind kind() const noexcept;
    // Firebird's GDS codes from the status vector, in order (isc_arg_gds entries); empty for
    // errors that did not come from Firebird.
    const std::vector<std::int64_t>& codes() const noexcept;
    bool has_code(std::int64_t code) const noexcept;
    int sqlcode() const noexcept;               // 0 when unknown
    const std::string& sqlstate() const noexcept; // "" when unknown
};
```

- [ ] **Step 1: Failing tests** on a `TempDatabase`: `select * from no_such_table` throws `Error` whose `codes()` contains `isc_dsql_relation_err` (335544580), `sqlcode() == -204`, `sqlstate() == "42S02"`; a unique-key violation has `isc_unique_key_violation` (335544665), SQLCODE -803, SQLSTATE "23000"; an `Error` made without codes has empty `codes()`, 0, "".
- [ ] **Step 2: Build; fails to compile** (`codes` missing).
- [ ] **Step 3: Implement.** Walk the status vector as `has_error_code` does (cstring takes three slots), collecting `isc_arg_gds` values and `isc_arg_sql_state`. `Client::load` looks up `isc_sqlcode` and `fb_sqlstate` (`GetProcAddress` / `dlsym`) on the module it loaded; keep the pointers in `Client`.
- [ ] **Step 4: Build and test; passes.**
- [ ] **Step 5: Commit** — `Core: Firebird's error codes, SQLCODE and SQLSTATE on Error`

---

### Task 2: Core — statement type, and DDL in its own transaction

**Files:**
- Modify: `src/FireStudio.Core/include/firestudio/core/query.h` (`StatementType`, `QueryResult::statement_type`, `QueryOptions::ddl_in_own_transaction`)
- Modify: `src/FireStudio.Core/src/firebird/statement.h`, `statement.cpp` (split `OpenStatement`)
- Modify: `src/FireStudio.Core/src/connection.cpp` (`QueryCursor::Impl::start`, `Transaction::open_query`)
- Modify: `src/FireStudio.Core/include/firestudio/core/connection.h` (document the option on `Transaction::open_query`)
- Test: `tests/FireStudio.Core.Tests/transaction_tests.cpp`, `query_tests.cpp`

**Interfaces — produces:**
```cpp
enum class StatementType { Other, Select, SelectForUpdate, Insert, Update, Delete, Ddl,
    ExecuteProcedure, SetGenerator, Savepoint, StartTransaction, Commit, Rollback };
struct QueryResult { /* … */ StatementType statement_type = StatementType::Other; };
struct QueryOptions {
    /* … */
    // For Transaction::open_query and execute: a statement Firebird prepares as DDL (or SET
    // GENERATOR) runs in a transaction of its own, committed at once, as isql does with AUTODDL
    // ON; the explicit transaction is left as it was. Ignored by Connection's own calls, where
    // every statement has its own transaction anyway.
    bool ddl_in_own_transaction = false;
};
```
`OpenStatement(status, attachment, prepare_in, sql, options)` prepares and describes; `unsigned type() const`; `void start(status, transaction, parameters)` builds the input and opens or executes.

- [ ] **Step 1: Failing tests.**
  - `statement_type` for: select, select … with lock, insert, update, delete, merge (Update or Insert as Firebird reports it), `create table` (Ddl), `grant` (Ddl), `comment on` (Ddl), `set generator` / `alter sequence … restart` (SetGenerator or Ddl, whichever Firebird reports — record it), `execute procedure`, `execute block` (ExecuteProcedure or Select), `savepoint s` (Savepoint).
  - With the option, in a transaction: `insert` into an existing table, then `create table t2 (…)`, then `rollback()` → t2 exists (from another connection), the insert is gone.
  - Without the option: the same sequence → t2 does not exist after rollback.
  - With the option, a failing DDL (`create table` with a duplicate name) throws `Error(Database)`; the transaction then still runs `select 1 from rdb$database`, and its earlier insert is still visible inside it.
  - With the option and a set stop flag on a DDL statement: throws `Cancelled`, the table does not exist.
- [ ] **Step 2: Build; fails to compile.**
- [ ] **Step 3: Implement.** Split `OpenStatement`; `QueryCursor::Impl::start` takes `prepare_in` and a function choosing the run transaction from the type. In `Transaction::open_query`, when the option is set and the type is DDL, make `query->transaction` a new `firebird::Transaction`, leave `query->owner` null, and start there (its `finish` commits it, inside the cancellable window like `Connection::open_query`). Map Firebird's `isc_info_sql_stmt_*` to `StatementType` in `statement.cpp` and set `result.statement_type`.
- [ ] **Step 4: Build and test; every core suite passes** (the split must not change any existing behaviour).
- [ ] **Step 5: Commit** — `Core: the statement type in results, and DDL in its own transaction`

---

### Task 3: Core — engine behaviour the script runner relies on

**Files:**
- Create: `tests/FireStudio.Core.Tests/script_engine_tests.cpp` (add to `FireStudio.Core.Tests.vcxproj` and its filters)
- Modify: `src/FireStudio.Core/include/firestudio/core/connection.h` (`Connection::create` takes the default character set separately)
- Modify: `src/FireStudio.Core/src/connection.cpp`

**Interfaces — produces:** `struct CreateOptions { int page_size = 16384; std::string default_charset; /* empty: the connection charset, as today */ };` `static std::unique_ptr<Connection> create(const ConnectionParameters&, const CreateOptions& = {});`. The existing `create(parameters, page_size)` callers move to it.

- [ ] **Step 1: Measure.** Each case runs twice through a helper: on a new `TempDatabase` (Engine13) and on `FixtureCopy("fb3-ods12.fdb")` (Engine12). First write them to print what happens (`MESSAGE`), run, and record the results in this plan:
  - (a) in one transaction: `create table t (id int)`, then `insert into t values (1)`, then commit.
  - (b) in one transaction: `create table t (id int not null primary key)`, then `create index ix on t (id)`, then `alter table t add constraint fk …` against another table.
  - (c) in one transaction: `create procedure p … ` then `execute procedure p`.
  - (d) the GDS codes for DROP of a missing table, view, procedure, function, trigger, index, generator, exception, domain, package and role.
  - (e) `create` with `default_charset = "WIN1252"` and connection charset UTF8: `rdb$database.rdb$character_set_name` is WIN1252, and a UTF8 string round-trips through a WIN1252 column.
- [ ] **Step 2: Pin.** Turn each measurement into assertions, per engine where they differ. The (d) codes become the list `harmless_drop_codes` documented in the test, which Milestone 2's "ignore harmless errors" copies.
- [ ] **Step 3: Implement** `CreateOptions` (only `isc_dpb_set_db_charset` changes source).
- [ ] **Step 4: Build and test; passes.**
- [ ] **Step 5: Commit** — `Core: the engine behaviour scripts rely on, measured on Engine13 and Engine12; a database's own default character set`

**Measured (2026-12-07, Firebird 5.0.4 Engine13 and 3.0.14 Engine12 — identical on both):**
- (a) A table created in a transaction cannot be used by DML in it: INSERT and SELECT fail with
  "Table unknown" (335544580, SQLCODE -204). The same for a column added in it (335544578, -206).
  The table exists after commit. → The one-transaction warning is needed whenever DML uses an
  object created or altered earlier in the script.
- (b) DDL may build on DDL in one transaction: an index and a foreign key on a new table work.
- (c) A procedure created in the transaction can be executed in it.
- (d) DROP of a missing object fails with isc_no_meta_update (335544351) first and a not-found code
  last, SQLCODE -607: table 336397206, view 336397207, procedure 336068748, function 336068649,
  trigger 336068755, index 336068656, sequence/generator 335544463, exception 336068752, domain
  336068697, package 336068864, role 336068763, ALTER TABLE … DROP column 336068784, DROP
  CONSTRAINT 336068738. 336397206 also ends "ALTER TABLE no_such ADD …", so "harmless" must
  look at the statement (a DROP) as well as the code.
- (e) A database created with default charset WIN1252 over a UTF8 connection reports WIN1252 and
  round-trips non-ASCII text.
- Statement types: WITH LOCK is a plain Select (FOR UPDATE is SelectForUpdate); SET GENERATOR is
  SetGenerator; ALTER SEQUENCE, GRANT, RECREATE and CREATE OR ALTER are Ddl; EXECUTE BLOCK without
  SUSPEND is ExecuteProcedure.

---

### Task 4: Bridge — codes, statement type, AUTODDL and create

**Files:**
- Modify: `src/FireStudio.Bridge/CoreException.h`, `CoreErrors.h`
- Modify: `src/FireStudio.Bridge/QueryResultData.h`, `QueryResultConversion.cpp`
- Modify: `src/FireStudio.Bridge/DatabaseTransaction.h`, `DatabaseTransaction.cpp`
- Modify: `src/FireStudio.Bridge/DatabaseConnection.h`, `DatabaseConnection.cpp`
- Test: `tests/FireStudio.App.Tests/Connections/DatabaseConnectionTests.cs`

**Interfaces — produces:**
- `CoreException.GdsCodes` (`IReadOnlyList<long>`, empty when none), `.SqlCode` (`int`), `.SqlState` (`String`, "" when none), `.HasCode(long)`.
- `enum class ResultStatementType` mirroring `StatementType`; `QueryResultData.StatementType`.
- `DatabaseTransaction.Execute(sql, parameters, maxRows, ddlInOwnTransaction, token)` and `OpenQuery(…, ddlInOwnTransaction, token)` overloads; the existing ones pass false.
- `DatabaseConnection.Create(settings, pageSize, defaultCharset)`; the existing `Create(settings)` calls it with 16384 and null.

- [ ] **Step 1: Failing tests**: an unknown table gives a `CoreException` with `GdsCodes` containing 335544580, `SqlCode == -204`, `SqlState == "42S02"`; `StatementType` is Select / Insert / Ddl; a DDL statement through a transaction with `ddlInOwnTransaction` survives `Rollback()`; `Create(settings, 8192, "WIN1252")` makes a database with page size 8192 and default charset WIN1252.
- [ ] **Step 2: Build; fails.**
- [ ] **Step 3: Implement** (conversion only).
- [ ] **Step 4: Build and test; passes.**
- [ ] **Step 5: Commit** — `Bridge: error codes, statement type, DDL in its own transaction, create with a default character set`

---

### Task 5: App — session layer

**Files:**
- Modify: `src/FireStudio.App/Connections/IDatabaseSession.cs` (`IDatabaseTransaction.OpenQueryAsync` overload, `IDatabaseConnector.CreateDatabaseAsync`)
- Modify: `src/FireStudio.App/Connections/FirebirdConnector.cs`, `EditorConnection.cs` (`EditorTransaction.OpenQueryAsync` overload)
- Modify: `tests/FireStudio.App.Tests/Support/Fakes.cs` (`FakeTransaction` records the flag per statement; `FakeConnector.CreateDatabaseAsync` records the call and returns a `FakeSession`)
- Test: `tests/FireStudio.App.Tests/Connections/EditorConnectionTests.cs`, `EmbeddedDatabaseTests.cs`

**Interfaces — produces:**
```csharp
// IDatabaseTransaction
Task<IQueryCursor> OpenQueryAsync(string sql, int maxRows, bool ddlInOwnTransaction, CancellationToken cancellationToken = default);
// IDatabaseConnector
// Creates a database and connects to it, without blocking the UI. defaultCharset null: the
// connection's charset. Throws CoreException when Firebird refuses (e.g. the file exists).
Task<IDatabaseSession> CreateDatabaseAsync(ConnectionSettings settings, int pageSize, string? defaultCharset, CancellationToken cancellationToken = default);
```
`EditorTransaction.OpenQueryAsync(sql, maxRows, ddlInOwnTransaction, token)` — gated like the existing one.

- [ ] **Step 1: Failing tests**: the editor transaction passes the flag through (fake); on the real engine, through `EditorConnection`, a DDL statement with the flag survives `RollbackAsync`; `CreateDatabaseAsync` on a temp path gives a session whose `Details` say dialect 3 and the given page size.
- [ ] **Step 2: Build; fails.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Build and test; passes.**
- [ ] **Step 5: Commit** — `App: DDL in its own transaction through the editor connection, and creating databases`

---

### Task 6: Docs and finish

- [ ] `docs/architecture.md`: the core section (error codes, statement type, `ddl_in_own_transaction`, `CreateOptions`), the Connections section (`CreateDatabaseAsync`, the editor transaction's overload).
- [ ] `roadmap.md`: under "Script executive", the first sub-item ticked: "Core: Firebird's error codes and statement type through every layer, DDL in its own transaction (isql's AUTODDL), creating a database with its own default character set; engine behaviour measured on Engine13 and Engine12 (`feature/script-core`)".
- [ ] Build and test Debug and Release; merge into `main` with `--no-ff`; delete the branch.
