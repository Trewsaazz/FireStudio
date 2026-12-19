# Saved & Shared Queries Library — Implementation Plan

A dedicated, searchable library of reusable SQL and Firebird DBA queries, distinct from chronological `QueryHistory`. Designed so solo users get an immediate, zero-setup card library persisted in `AppDataFolder`, and teams can share queries cleanly through Git/folder-backed `.sql` files or `.json`/`.zip` bundles without changing the UI model.

---

## 1. Overview & Architectural Constraints

### Scope & layer boundaries

- **App-only feature:** Everything lives in `src/FireStudio.App/Features/SavedQueries/` and `tests/FireStudio.App.Tests/Features/SavedQueries/` (plus small integration hooks in `ShellViewModel`, `MainWindow.xaml`, `PaneTemplates.xaml`, `CommandPalette`, `History`, `SqlEditor`, and `Resources`).
- **No `FireStudio.Core` or `FireStudio.Bridge` changes:** All database execution, metadata, and safety checks reuse `IDatabaseSession`, `SqlEditorViewModel`, `ScriptRunner`, `SqlLexer`, `SqlScript`, `SqlExecutionGuard`, `ParameterPromptDialog`, and `ResultExport`.
- **Singleton document pane (`DocumentViewModel`), not a narrow tool panel:**
  - `SavedQueriesViewModel` derives from `DocumentViewModel` (`ContentId = "saved-queries"`, `DocumentIcon.Sql` or dedicated icon).
  - It does **not** implement `IDatabaseDocument`, so it stays open across disconnects and connection switches.
  - Opened via **View → Saved Queries** (`view.savedQueries`), **Command Palette** (`Ctrl+K`), or after saving a query from an editor/history entry.
- **Zero duplicated SQL execution logic:**
  - **Open in SQL Editor** creates/activates a `SqlEditorViewModel` with the card's SQL on the resolved target database.
  - **Run** opens a SQL tab (or targets the active/selected connection) and delegates to its existing `RunCommand`, reusing `SqlExecutionGuard`, `:param` prompting, cancellation, result loading, CSV export, and `QueryHistory`.
  - Phase 4 **Multi-DB Read-Only Run** uses `IDatabaseSession.OpenAnotherAsync` + `BeginReadOnlySnapshotAsync` (matching `Features/Monitoring`) so Firebird enforces read-only isolation on a dedicated attachment.

### Design system & repo rules

- **Theming (`docs/theme.md`, `ThemeRulesTests`):** All colors, fonts, radii, and spacing use `DynamicResource` (`Brush.*`, `Font.*`, `FontSize.*`, `Text.*`, `Gap.*`, `Inset.*`).
  - Multi-line descriptions use `Text.Paragraph` (`LineHeight.Body`, block line stacking).
  - Search/filter inputs use `theming:Placeholder.Text`.
  - SQL previews use `Font.Code` on `Surface.Sunken`.
  - **No nested `ScrollViewer` wheel traps (known-bugs #11):** The scrollable card list owns the single `ScrollViewer`; card previews and inline editors must not swallow mouse-wheel events when they have nothing to scroll.
  - **Icons:** Reuse existing Lucide glyphs in `Theming/Icons.xaml` (`Icon.FileCode`, `Icon.Play`, `Icon.Pin`, `Icon.Folder`, `Icon.Search`, `Icon.Trash`, `Icon.Plus`, `Icon.Save`, `Icon.RefreshCw`, `Icon.Upload`, `Icon.Download`, `Icon.TriangleExclamationPoint`). Add new Lucide SVGs only if needed via `eng/generate-icons.ps1`.
- **Localization (`LocalizationTests`):** Every user-facing string goes in both `Strings.resx` and `Strings.es.resx` under the `SavedQueries_` prefix with matching `{0}` placeholders.
- **Storage separation from Day 1:** Shareable query content (`Title`, `Description`, `Sql`, `Folder`, `Tags`, `Parameters`, optional `ConnectionId`) is kept strictly separate from local-only state (`LastRunUtc`, `RunCount`, `LastParameters`, local pin overrides for shared/built-in cards, and local SQL revisions) so Phase 3 Git-backed folders never produce noisy diffs.

---

## 2. Domain Model & File Formats

### Core domain types (`Features/SavedQueries/SavedQuery.cs`)

```csharp
public enum SavedQuerySourceKind { Local, BuiltIn, SharedFolder }

public enum SavedQuerySafetyKind { ReadOnly, Write, Destructive }

public sealed record SavedQueryParameter(
    string Name,
    string Description = "",
    string TypeHint = "",
    string DefaultValue = "");

public sealed record SavedQuery
{
    public required Guid Id { get; init; }
    public required string Title { get; init; }
    public string Description { get; init; } = string.Empty;
    public required string Sql { get; init; }
    public string Folder { get; init; } = string.Empty; // slash-delimited, e.g. "Diagnostics/Transactions"
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<SavedQueryParameter> Parameters { get; init; } = [];
    public Guid? ConnectionId { get; init; } // null = Global; set = scoped to a SavedConnection
    public bool IsPinned { get; init; }
    public DateTimeOffset CreatedUtc { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; }
}
```

### Phase 3 & Phase 4 supporting types

```csharp
public sealed record SharedLibraryConfig(
    Guid Id,
    string Name,
    string FolderPath,
    bool IsReadOnly = false);

public sealed record SavedQueryRevision(
    DateTimeOffset SavedUtc,
    string Sql,
    string Title);

public sealed record SavedQueryLocalState(
    string QueryKey, // e.g. "local:<guid>", "builtin:<id>", "shared:<libId>/<relPath>"
    DateTimeOffset? LastRunUtc = null,
    int RunCount = 0,
    bool? PinnedOverride = null,
    IReadOnlyDictionary<string, SqlParameterValue>? LastParameters = null,
    IReadOnlyList<SavedQueryRevision>? Revisions = null);
```

### File paths & persistence formats

All local app files resolve through `AppDataFolder` (automatically supporting `%APPDATA%\FireStudio\` and portable `FireStudioData\`):

1. **Local library (`saved-queries.json`, Phase 1):**
   - Versioned JSON (`{ "version": 1, "queries": [ ... ] }`), written atomically via temp-file + replace, quarantining unreadable JSON to `saved-queries.json.bad` (matching `SettingsStore`).
2. **Local-only sidecar (`saved-queries-local.json`, Phase 4):**
   - Stores `SavedQueryLocalState` keyed by stable `QueryKey`. Never written into shared folders.
3. **Shared folder `.sql` files (Phase 3):**
   - Each query is a clean UTF-8 `.sql` file in the configured folder; subdirectories map to `Folder` (e.g. `Diagnostics/Horizon.sql` → `Folder = "Diagnostics"`).
   - Lightweight, Git-diff-friendly header block at the top of the file:
     ```sql
     -- @title: Transaction horizon & gap
     -- @description: Shows OIT, OAT, OST, Next transaction and active gap.
     -- @tags: transactions, diagnostics, firebird
     -- @param: min_gap | integer | 1000 | Minimum transaction gap to highlight
     SELECT ...
     ```
   - Plain `.sql` files with no `@` headers are still loaded cleanly (title derived from filename, empty description/tags). Unknown `-- @...` directives are preserved untouched on save.

---

## 3. Phase 1 — Core Card Library & Quick Actions

### Goal
Give users a fast, searchable, inline-editable card library for saving, organizing by connection scope, and running/opening reusable queries.

### Affected files & components

| Area | Files | Responsibility |
| --- | --- | --- |
| **Domain & Store** | `Features/SavedQueries/SavedQuery.cs`, `SavedQueryStore.cs` | Record model, `AppDataFolder` persistence (`saved-queries.json`), CRUD, `Changed` event, `.bad` quarantine |
| **ViewModels** | `Features/SavedQueries/SavedQueriesViewModel.cs`, `SavedQueryCardViewModel.cs` | Scrollable filtered card list, search across title/description/tags/SQL, Global vs. connection filter, inline title/description/tag/SQL editing, card actions |
| **Views** | `Features/SavedQueries/SavedQueriesView.xaml`, `SavedQueriesView.xaml.cs` | Toolbar (New Query, Search, Scope filter), virtualized/scrollable card list, inline-editable card layout, expandable SQL editor (`SqlTextEditor` created/bound on expand) |
| **Save Dialog** | `Features/SavedQueries/SaveQueryDialog.xaml`, `.xaml.cs` (or `IDialogService.PromptSaveQuery`) | Quick modal when saving from SQL Editor or Query History (Title, Description, Tags, Global vs. current connection) |
| **Shell & Commands** | `ShellViewModel.cs`, `MainWindow.xaml`, `PaneTemplates.xaml`, `App.xaml.cs`, `Commands/Keymaps.cs` | Register `view.savedQueries` (**View → Saved Queries**) and `sql.saveToLibrary` (**Query → Save to Library**), singleton `SavedQueryStore` in DI |
| **Editor & History** | `SqlEditorViewModel.cs`, `SqlEditorView.xaml`, `QueryHistoryViewModel.cs`, `QueryHistoryView.xaml` | "Save to Library" button/menu item on SQL tabs (uses selection if non-empty, else full text) and Query History entries |
| **Command Palette** | `CommandPaletteItem.cs`, `CommandPaletteViewModel.cs` | Add `CommandPaletteGroup.SavedQueries` + `CommandPaletteIcon.SavedQuery` so `Ctrl+K` searches saved query titles, descriptions, and tags |
| **Localization** | `Resources/Strings.resx`, `Resources/Strings.es.resx` | `SavedQueries_*`, `Command_ViewSavedQueries`, `Command_SqlSaveToLibrary` keys |

### Card UX details

- **Collapsed card (default):**
  - Header: Inline-editable **Title** (`TextBox` styled cleanly as a heading; `Enter` or `LostFocus` commits trimmed non-empty title, `Esc` reverts), **Scope badge** (`Global` or connection alias pill), **Actions** (**Run**, **Open in SQL Editor**, **Copy SQL**, **Duplicate**, **Delete**).
  - Body: Inline-editable **Description** (`Text.Paragraph` multi-line `TextBox` with `Placeholder.Text`), **Tags** strip (chips + quick add/remove), and a compact 4-line read-only SQL preview (`Font.Code`, `Surface.Sunken`) with an **Edit SQL** expand toggle.
- **Expanded card:** Reveals an embedded `SqlTextEditor` (reusing syntax highlighting and formatting) with **Save SQL** / **Revert** or auto-save on blur, avoiding heavy AvalonEdit instances for collapsed cards.
- **Delete:** Always confirms via `IDialogService.Confirm`.
- **Target resolution on Run / Open:**
  - **Open in SQL Editor** always opens a brand-new `SqlEditorViewModel` tab (never overwriting an existing tab's text).
  - **Run** executes against a resolved target database:
    - If the card is scoped to a `SavedConnection` that is connected, use it; if disconnected, offer to connect it (`ConnectionCoordinator`) or pick another open connection.
    - If the card is `Global`: if 1 database is connected, run against it; if more than 1 database is connected, prompt the user to choose which connected database to run on; if 0 are connected, prompt/offer to connect.

### Phase 1 Tests & Acceptance Criteria

- **Tests (`tests/FireStudio.App.Tests/Features/SavedQueries/`):**
  - `SavedQueryStoreTests`: round-trip JSON persistence, atomic write, `.bad` quarantine on corrupt JSON, duplicate/delete/update events.
  - `SavedQueriesViewModelTests`: search filtering (title, description, tags, SQL), scope filtering, inline title/description validation (`Esc` revert, blank title rejection), duplicate, delete confirmation, saving from SQL selection vs. full text, saving from Query History.
  - `SavedQueriesViewTests` (`Sta.Run` + `BindingErrors`): renders cards with zero binding errors, mouse-wheel scrolling over cards reaches the outer `ScrollViewer`.
  - `CommandPaletteViewModelTests`: saved queries appear in `Ctrl+K` results and open/focus the query.
  - `LocalizationTests` & `ThemeRulesTests`: pass with all new strings and XAML.
- **Acceptance:** User can open **View → Saved Queries**, create/edit cards inline (title, description, tags, SQL), save queries from SQL tabs or Query History, find them in `Ctrl+K`, and run or open them in a SQL editor tab across restarts.

---

## 4. Phase 2 — Organization, Parameters & Firebird Starter Pack

### Goal
Add folder organization, pinned cards, rich `:param` metadata, safety badges, and an opt-in built-in Firebird 3–5 DBA diagnostic starter pack.

### Affected files & components

| Area | Files | Responsibility |
| --- | --- | --- |
| **Classification & Params** | `Features/SavedQueries/SavedQueryClassifier.cs` | Uses `SqlLexer` + `SqlScript.Split` to classify SQL as `ReadOnly`, `Write`, or `Destructive`, and reconciles `SqlExecutionGuard.ExtractNamedParameters` with `SavedQuery.Parameters` |
| **Starter Pack** | `Features/SavedQueries/BuiltInStarterQueries.cs` | Read-only Firebird 3–5 DBA starter queries, cloneable via **Duplicate to My Queries** |
| **Parameter Prompt** | `Features/SqlEditor/SqlExecutionGuard.cs`, `ParameterPromptDialog.xaml/.cs` | Extend `SqlParameterInput` with optional `Description`, `TypeHint`, `DefaultValue`; display hints and prefill defaults in `ParameterPromptDialog` |
| **Library UI & VM** | `SavedQueriesViewModel.cs`, `SavedQueryCardViewModel.cs`, `SavedQueriesView.xaml` | Left folder sidebar (`All`, `Pinned`, `Unfiled`, slash-folder tree, plus dedicated **Starter Pack** filter), folder create/rename/delete (moves queries to parent/Unfiled, never deletes queries), card Pin toggle, Safety badge, inline parameter metadata editor |

### Built-in Firebird 3–5 DBA Starter Pack (read-only, behind Starter Pack filter)

Kept out of the main `All` view by default so they never clutter a user's personal queries; shown only when selecting the **Starter Pack** filter/section in the sidebar, where users can run or clone any entry into their own library via **Duplicate to My Queries**:

1. **Transaction horizon & gap** (`MON$DATABASE` + `MON$TRANSACTIONS` OIT/OAT/OST/Next gap)
2. **Active attachments & clients** (`MON$ATTACHMENTS` user, remote address, process, state)
3. **Currently running statements** (`MON$STATEMENTS` + `MON$ATTACHMENTS` excluding `CURRENT_CONNECTION`)
4. **Database page & I/O summary** (`MON$DATABASE` page size, pages, SQL dialect, sweep interval)
5. **Index selectivity & inactive indexes** (`RDB$INDICES` + `RDB$INDEX_SEGMENTS`)
6. **Generators / sequences current values** (`RDB$GENERATORS` system-filtered)
7. **Triggers & inactive triggers** (`RDB$TRIGGERS` relation, type, sequence, active flag)
8. **Table & view row-level object inventory** (`RDB$RELATIONS` user tables, views, external/GTT flags)

*(All starter queries must use system tables/columns compatible with both Firebird 3.0 ODS 12.0 and Firebird 5.0 ODS 13.1.)*

### Safety & Parameter Behavior

- **Live `:param` reconciliation:** Editing SQL calls `SqlExecutionGuard.ExtractNamedParameters`. New `:param` names are appended to `SavedQuery.Parameters`; existing ones keep their user-authored `Description`, `TypeHint`, and `DefaultValue`.
- **Safety badge & Production guard:** Cards classified `Write` or `Destructive` show a clear badge (`Brush.Status.Warning` / `Brush.Status.Error` + icon). One-click **Run** on a `Production` connection requires explicit confirmation via `IDialogService.Confirm` before execution (in addition to `SqlExecutionGuard` checks inside the SQL tab).

### Phase 2 Tests & Acceptance Criteria

- **Tests:**
  - `SavedQueryClassifierTests`: read-only `SELECT`/`WITH`, `INSERT`/`UPDATE`/`DELETE`/`MERGE`/`EXECUTE`, and `DROP`/`ALTER`/unguarded DML classification; `:param` reconciliation preserving descriptions/defaults.
  - `BuiltInStarterQueriesDatabaseTests` (`[Collection(nameof(CoreRuntimeTests))]`): executes **every** starter query against real embedded Firebird 3 (`fb3-ods12.fdb`) and Firebird 5 (`fb4-ods13.fdb` / temp FB5 DB) via `FirebirdConnector`, asserting zero SQL errors.
  - `ParameterPromptDialogTests` (`Sta.Run`): verifies parameter description, type hint, and default value prefill.
  - `SavedQueriesViewModelTests`: folder create/rename/delete without data loss, pinned-first ordering, starter query duplication into local store.
- **Acceptance:** Users can organize queries into folders, pin favorites, document `:param` defaults/hints that appear at Run time, see write/destructive badges, and run or clone built-in Firebird 3–5 DBA queries.

---

## 5. Phase 3 — Shared Team Libraries (Git / Folder Sync & Bundles)

### Goal
Allow teams to share query libraries via any folder (Git repository, OneDrive/SharePoint, network share) with clean `.sql` diffs, live reload, conflict protection, and `.json`/`.zip` bundle import/export.

### Affected files & components

| Area | Files | Responsibility |
| --- | --- | --- |
| **Codec & Path Safety** | `Features/SavedQueries/SharedQueryFileCodec.cs` | Lossless parse/serialize of `-- @title:`, `-- @description:`, `-- @tags:`, `-- @param:` header directives + SQL body; preserves unknown directives; sanitizes filenames (rejects `..`, invalid chars, Windows reserved names `CON`/`PRN`/`NUL`/`COM1`–`LPT9`, resolves collisions) |
| **Shared Store & Watcher** | `Features/SavedQueries/SharedQueryLibrary.cs`, `SharedLibraryWatcher.cs` | Loads `.sql` files recursively from a configured folder; debounced `FileSystemWatcher` (250 ms burst coalescing, thread-pool → UI `Dispatcher` marshaling, SHA-256 self-write suppression, clean `Dispose`) |
| **Bundle Import / Export** | `Features/SavedQueries/QueryBundleSerializer.cs` | Export/import selected queries or folders as `.json` or `.zip` bundles; zip-slip path validation (`Path.GetFullPath` prefix check), entry/size limits, duplicate handling (Skip / Keep Both / Overwrite) |
| **UI & Settings** | `Features/SavedQueries/SharedLibrariesDialog.xaml/.cs`, `AppSettings.cs`, `SettingsStore.cs`, `IDialogService.cs` (`PickFolder`), `FakeDialogService` | Manage attached shared folders (name, path, read-only flag), inline offline/unreachable folder warning banner with **Retry**, Import/Export toolbar actions |

### Conflict & Resilience Rules

- **External edit conflict detection:** Each loaded shared query tracks `LastKnownHash` (SHA-256 of file bytes). Before saving an in-app edit back to disk, compare the current file hash with `LastKnownHash`. On mismatch, prompt via `IDialogService.Choose`: **Overwrite**, **Save as Copy**, or **Reload External**.
- **Offline / unreachable folder:** If a shared folder is missing or offline (e.g. disconnected VPN/share), startup never fails and local/built-in queries remain available; the library view shows a non-blocking warning banner with **Retry**.
- **Read-only shared folders:** When `IsReadOnly = true` (or filesystem permissions deny writes), cards show a read-only indicator and offer **Duplicate to My Queries** instead of in-place editing.

### Phase 3 Tests & Acceptance Criteria

- **Tests:**
  - `SharedQueryFileCodecTests`: round-trip headers, multi-line descriptions, parameter directives, plain `.sql` fallback without headers, unknown-directive preservation, path-traversal and reserved-filename sanitization.
  - `SharedLibraryWatcherTests`: debounced external file add/modify/delete reload, self-write suppression, conflict detection (`Overwrite` / `Save as Copy` / `Reload`), missing folder resilience + retry, clean disposal.
  - `QueryBundleSerializerTests`: `.json` and `.zip` round-trip, zip-slip rejection, duplicate resolution modes (`Skip`, `KeepBoth`, `Overwrite`).
- **Acceptance:** Attaching a local Git/shared folder loads `.sql` queries into the card library, reflects external `git pull` edits live, writes clean header-annotated `.sql` files back on edit without touching local-only metadata, and safely imports/exports `.json`/`.zip` bundles.

---

## 6. Phase 4 — Power Workflows (Usage Stats, Local Revisions & Multi-DB Run)

### Goal
Add local-only usage tracking and revision history (kept out of shared files), plus read-only diagnostic execution across multiple open connections.

### Affected files & components

| Area | Files | Responsibility |
| --- | --- | --- |
| **Local Sidecar Store** | `Features/SavedQueries/SavedQueryLocalStateStore.cs` | Persists `saved-queries-local.json` (`LastRunUtc`, `RunCount`, `LastParameters`, `PinnedOverride`, bounded `Revisions` max 20/query, deduplicated on identical SQL) |
| **Revisions UI** | `Features/SavedQueries/SavedQueryRevisionDialog.xaml/.cs` | Lists local SQL revisions for a card with timestamp, line diff preview, and one-click **Restore** |
| **Multi-DB Picker & Runner** | `Features/SavedQueries/MultiDbRunDialog.xaml/.cs`, `MultiDbQueryResultViewModel.cs` (`DocumentViewModel`, `IStoppableDocument`), `MultiDbQueryResultView.xaml/.cs`, `PaneTemplates.xaml` | Select 2+ open connections, prompt `:param` values once, run read-only snapshots concurrently with bounded parallelism (`SemaphoreSlim(4)`), show per-database result tabs, status (`Queued`/`Running`/`Succeeded`/`Failed`/`Cancelled`), cancel-one/cancel-all, and CSV export via `ResultExport` |

### Safety & Lifecycle Rules for Multi-DB Run

- **Read-only enforcement (two layers):**
  1. **UI/VM gate:** Multi-DB Run is enabled **only** when `SavedQueryClassifier` classifies the SQL as `ReadOnly` (single/multi `SELECT`/`WITH` statements).
  2. **Engine gate:** Each target connection opens a dedicated attachment via `IDatabaseSession.OpenAnotherAsync` and executes inside `BeginReadOnlySnapshotAsync`, so Firebird itself rejects any write attempt.
- **Lifecycle:** Closing the `MultiDbQueryResultViewModel` tab cancels its `CancellationTokenSource`, discards late-arriving results, and disposes each temporary attachment after in-flight work finishes. Disconnecting one target database cancels/marks that target's run without crashing the others.

### Phase 4 Tests & Acceptance Criteria

- **Tests:**
  - `SavedQueryLocalStateStoreTests`: usage count/timestamp updates, sort orders (`Pinned + Title`, `Recently Used`, `Most Used`, `Recently Updated`), revision cap (20) + deduplication + restore, verification that shared `.sql` files are untouched when local stats/revisions update.
  - `MultiDbQueryResultViewModelTests`: rejects `Write`/`Destructive` queries, runs read-only queries across multiple `FakeSession` instances, single parameter prompt shared across targets, cancel-one, cancel-all, disconnect mid-run, late result disposal.
  - `MultiDbQueryDatabaseTests` (`[Collection(nameof(CoreRuntimeTests))]`): runs a diagnostic query simultaneously across real embedded Firebird 3 and Firebird 5 databases and verifies both result sets.
- **Acceptance:** Usage stats and SQL revision history work for both local and shared queries without polluting shared Git files, and read-only diagnostic cards can be run across multiple open Firebird databases in one view.

---

## 7. Risks, Edge Cases & Verification Strategy

| Risk / Edge Case | Mitigation |
| --- | --- |
| **Mouse wheel swallowed by card controls (known-bugs #11)** | Keep collapsed card previews non-scrolling; bind wheel pass-through on expanded `SqlTextEditor` when not actively focused/scrollable; test in `SavedQueriesViewTests` |
| **`FileSystemWatcher` bursts & UI thread crashes** | Coalesce events over 250 ms, compare SHA-256 hashes to ignore self-writes, marshal all collection updates to `Dispatcher` |
| **Zip-slip / unsafe filenames in bundles or shared folders** | Canonicalize paths with `Path.GetFullPath`, verify prefix containment, strip/reject `..` and Windows reserved names |
| **Firebird 3 vs. Firebird 5 catalog differences in starter pack** | Test every built-in starter query against real `fb3-ods12.fdb` and FB5 databases in `CoreRuntimeTests` |
| **Multi-DB attachment leaks on tab close or disconnect** | Track per-target CTS + dispose `OpenAnotherAsync` session in `finally` after awaiting in-flight execution |

### Verification per phase

- **Build:** `.\eng\build.cmd Debug x64` (and `Release x64` before merging each phase).
- **Targeted App tests:**
  ```powershell
  & "tests\FireStudio.App.Tests\bin\x64\Release\net10.0-windows\FireStudio.App.Tests.exe" `
    --filter-class "*SavedQueries*" `
    --filter-class "*CommandPalette*" `
    --filter-class "*ParameterPrompt*" `
    --filter-class "*Localization*" `
    --filter-class "*ThemeRules*"
  ```
- **Embedded DB tests (Phases 2 & 4):** add `--filter-class "*BuiltInStarterQueriesDatabaseTests*"` / `--filter-class "*MultiDbQueryDatabaseTests*"`.
- **Docs & Graph:** Update `docs/architecture.md`, `docs/project-layout.md`, `docs/roadmap.md`, and `docs/release-notes-1.2.md`, then run `/graphify . --update` after each phase.
