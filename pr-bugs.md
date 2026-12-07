# PR bugs — script executive, milestone 1 (`feature/script-core`)

Findings from the cloud review (ultrareview) of the milestone 1 merge on `main`. **Every entry must
be fixed, or dismissed with a reason, before milestone 2 (`feature/script-engine`) starts.** Tick
each one when it is done, with the commit that fixed it.

All three are nits: nothing breaks today, but each would mislead or drift later.

## 1. [x] Status-vector walk and SQLCODE extraction duplicated (nit)

- **Where:** `src/FireStudio.Core/src/firebird/client.cpp` — `throw_error` (around lines 245–256) and `describe_problem` (around lines 203–223).
- **What:** the new `for_each_argument` helper holds the status vector's stride rule (`isc_arg_cstring` takes three slots), but `describe_problem` still walks the vector with its own loop. The SQLCODE-from-`isc_sqlerr` rule is also written twice, and the two copies disagree: `throw_error` keeps the **first** `isc_sqlerr`, `describe_problem` the **last**, and only `throw_error` falls back to fbclient's `isc_sqlcode`.
- **Effect:** `Connection::check` can report `SqlProblem.sqlcode = 0` for a statement whose failure, when run, gives `Error::sqlcode()` = -607 or -901. A change to one walker has to be copied to the other by hand.
- **Fixed in af1643e:** a shared `sqlcode_of` (first `isc_sqlerr`, then fbclient's mapping) used by `throw_error` and `describe_problem`, which now uses `for_each_argument`; test: check and execute give the same SQLCODE.
- **Fix (planned):** convert `describe_problem` to `for_each_argument`; one shared helper gives the SQLCODE (first `isc_sqlerr`, then the `isc_sqlcode` fallback) to both. Add a check test that pins the SQLCODE for a status without `isc_sqlerr`.

## 2. [x] `StatementType::SelectForUpdate` comment contradicts measured behaviour (nit)

- **Where:** `src/FireStudio.Core/include/firestudio/core/query.h:88`.
- **What:** the comment says it covers "SELECT … FOR UPDATE or WITH LOCK". Firebird reports WITH LOCK as a plain `Select`, as measured in `query_tests.cpp:353-354` and `script_engine_tests.cpp:173` and stated in the bridge mirror (`QueryResultData.h:25`).
- **Effect:** a caller trusting the header (the planned script runner) would not detect `WITH LOCK` results. It would keep their cursors open while they hold row locks, which the editor avoids on purpose (`SqlEditorViewModel.cs:558`).
- **Fixed in af1643e:** the comment now says WITH LOCK comes as Select and must be detected from the text.
- **Fix (planned):** comment: "SELECT … FOR UPDATE (WITH LOCK comes as Select)". Note in the milestone 2 plan that WITH LOCK must still be detected from the text.

## 3. [x] Default page size repeated in the bridge (nit)

- **Where:** `src/FireStudio.Bridge/DatabaseConnection.cpp:106`.
- **What:** the parameterless `DatabaseConnection::Create(settings)` now calls `Create(settings, 16384, nullptr)`, a second copy of the default in `CreateOptions::page_size` (`connection.h:46`).
- **Effect:** if one default changes and the other does not, databases created through the bridge and through the core get different page sizes.
- **Fixed in af1643e:** `Create(settings)` passes page size 0, which leaves `CreateOptions` at the core's default; test: `Create_WithoutOptions_UsesTheCoresDefaults`.
- **Fix (planned):** have the parameterless overload use `CreateOptions{}` (call `Connection::create(parameters)`). Or share one path where a page size of 0 means "the core's default".
