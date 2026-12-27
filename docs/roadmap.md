# FireStudio Roadmap

The long-term goal: match and eventually beat what other clients can do, with a modern UI and none of the 2004-era baggage. This list is essentially what a Firebird client should do, broken into phases so the project has a sane build order instead of trying to do everything at once.

Nothing here is set in stone — phases can reorder, and some items may get cut if they turn out to be dead weight nobody actually uses.

**Release 1.0 = every item above [After 1.0](#after-10) done**, including the [Release](#release) items. Until then releases are previews (0.x).

**Contents:** [Where things stand](#where-things-stand) · [IMPORTANT](#important) · [Technical decisions](#technical-decisions) · [Phase 0 — Foundation](#phase-0--foundation) · [Phase 1 — Core Browsing & Data Editing](#phase-1--core-browsing--data-editing) · [Phase 2 — SQL & Development Tools](#phase-2--sql--development-tools) · [Design system & UI](#design-system--ui) · [Phase 3 — Schema & Metadata Tools](#phase-3--schema--metadata-tools) · [Phase 4 — Administration](#phase-4--administration) · [Phase 5 — Monitoring & Performance](#phase-5--monitoring--performance) · [Phase 6 — Import / Export / Reporting](#phase-6--import--export--reporting) · [Phase 7 — Quality of Life](#phase-7--quality-of-life) · [Release](#release) · [After 1.0](#after-10) · [Out of scope](#explicitly-out-of-scope-for-now) · [Architecture readiness audit](#appendix-architecture-readiness-audit-2026-12-07)

## Where things stand

- **Next up:** CSV/ODBC import in [Phase 6](#phase-6--import--export--reporting). The Phase 5 follow-ups and open verification steps are listed under each item.
- **Design system:** the [Weightless redesign](redesign-roadmap.md#4-ordered-tasks) is complete. Remaining UI enhancements are tracked below.
- **Beta 0.9.0:** fixes for the first-connect "unavailable database" (#13), the comparer script sections (#14) and settings that did not survive a restart (#15), plus three new settings (line numbers, wrapping of long lines, check for updates at startup). Released on the website with 0.8.0 kept as an earlier version.
- **Known bugs:** every entry in [known-bugs.md](known-bugs.md) is closed (including #12 to #15). New bugs are fixed before new features.
  - [x] Fix known runtime bugs ([known-bugs.md](known-bugs.md)) before continuing (#4 was not a bug; #5, the results pane, in `fix/sql-results-pane`)
- **1.2.1 fixes:** the 1.2 audit found 29 issues (9 must-fix). Each has its fix and tests in [audit-findings-and-fixes.md](../firestudio_1.2.1_implementations/audit-findings-and-fixes.md). A finding goes into [known-bugs.md](known-bugs.md) when work on it starts.
  - [x] Fix the 1.2.1 audit findings (1-29). See [known bugs 19–45](known-bugs.md).
  - [ ] Load catalog metadata in bulk for schema comparison and reports, checking the results against existing fixtures (#15).
  - [ ] Rebuild past debugger steps from retained events and a checkpoint in limited-history mode (#25).
  - [ ] Offer to reconnect when changing read-only mode on an open connection (#8).
  - [ ] Consider merging concurrent settings and profile edits on save (#11).
  - [ ] Verify the installer's Authenticode signature once Windows code signing is available (#14).

## IMPORTANT

High-priority DBA and Firebird administration features:

- [x] **SSH tunneling & wire encryption:** built-in SSH tunnel (bastion/jump host with key or password auth) and explicit `WireCrypt` / auth plugin settings per saved connection (loopback SSH end-to-end tests still to be run)
- [x] **True Read-Only connection mode & connection organization:** client-enforced read-only toggle per saved connection (`isc_tpb_read`, blocking grid edits, DDL, and drops), connection folders/groups (e.g. Dev/Staging/Prod), and export/import of saved connections
- [x] **Per-query execution I/O stats & Firebird 5 `RDB$PROFILER`:** runtime execution statistics per SQL run (per-table indexed vs. natural reads, fetches, marks, inserts/updates/deletes, memory) and a Firebird 5 `RDB$PROFILER` UI for line-by-line PSQL timing inside procedures and triggers
- [x] **Live session control in Monitoring:** cancel a runaway statement (`DELETE FROM MON$STATEMENTS`), terminate a hung attachment (`DELETE FROM MON$ATTACHMENTS`), and highlight the oldest active transaction holding back garbage collection/sweep
- [x] **Data Pump & richer data formats:** transfer tables or query results between two open Firebird connections (Data Pump), plus JSON, `.xlsx`, and `INSERT` / `UPDATE OR INSERT` script export and import
- [x] **`nbackup` physical/incremental backup & lock/unlock UI:** level 0/1/2 incremental backups, lock/unlock for filesystem or VM snapshots, and fixup alongside `gbak`
- [x] **Visual editors for PSQL Functions and Packages:** `ObjectEditor` forms and live DDL preview for `CREATE OR ALTER FUNCTION` and `CREATE OR ALTER PACKAGE` (header + `PACKAGE BODY`)
- [x] **Polished detached / floating windows:** custom FireStudio chrome, 36 px title bar, flame mark, Windows-style caption buttons, and island canvas inset on detached AvalonDock document and tool windows (`LayoutDocumentFloatingWindowControl`, `LayoutAnchorableFloatingWindowControl`)
- [x] **First-launch interactive setup wizard:** 5-step onboarding wizard (`Welcome & Language → Appearance & Density → Editor & Grid → Shortcuts → Startup & Multi-Monitor`) with **Skip setup**, **Use default** per step, Back/Next navigation, live previews, and `tools.setupWizard` Command Palette re-launch

### Saved & Shared Queries Library (`feature/saved-queries-library`)

A dedicated, searchable library of reusable SQL and DBA queries (distinct from chronological Query History), designed for both solo work and team sharing ([saved-queries-library.md](plans/saved-queries-library.md)):

- [x] **Phase 1 — Core card library & quick actions**
  - Dedicated menu item (`View > Saved Queries`) and Command Palette (`Ctrl+K`) lookup opening a scrollable card list
  - Cards with inline-editable titles, editable multi-line descriptions, SQL preview/editor, tags, and scope badge (Global vs. connection-specific)
  - Card actions: **Open in SQL Editor**, **Run** (using the existing `:param` prompt), **Copy SQL**, **Duplicate**, and **Delete**
  - **Save to Library** action from SQL Editor tabs/selection and Query History entries
  - Live search and filter across title, description, tags, and SQL body; portable-mode-aware persistence via `AppDataFolder`
- [x] **Phase 2 — Organization, parameters & Firebird starter pack**
  - Folders/collections and pinned/favorite cards at the top of the list
  - Automatic `:param` detection with editable parameter descriptions, types, and default values
  - Write/destructive query badge with extra `Production` confirmation on one-click Run
  - Opt-in built-in Firebird 3–5 DBA starter pack behind a dedicated **Starter Pack** filter (kept out of the main list by default; verified against embedded Firebird 3 and 5) that users can run or clone
- [x] **Phase 3 — Shared team libraries**
  - External shared folder support (Git repo, OneDrive/SharePoint, network share) storing each query as a clean `.sql` file with lightweight header metadata (`-- @title:`, `-- @description:`, `-- @tags:`, `-- @param:`) so diffs stay readable
  - File watcher for live reload (e.g. after `git pull`) with conflict-safe saving
  - Import and export of folders or selected cards as `.json`/`.zip` bundles with duplicate handling
- [x] **Phase 4 — Power workflows**
  - Local-only usage metadata (last run, run count, "Recently/Most used" sort kept out of shared files so Git stays clean)
  - Lightweight local revision history on card SQL edits
  - Multi-database run: execute a read-only diagnostic card across multiple selected connections with per-database result tabs

## Technical decisions

- **Architecture:** native C++ core → thin C++/CLI bridge → C# WPF application
- **Minimum Firebird version:** 3.0 (uses the OO API; 2.5 and older are not supported)
- **Embedded engines:** Firebird 5's Engine13 opens ODS 13.x and creates new databases; Firebird 3.0's Engine12 is bundled beside it and opens ODS 12.0 files that Engine13 turns down (see the README's compatibility table)

## Phase 0 — Foundation

### Project groundwork

- [x] Solution scaffolding — native C++ core, C++/CLI bridge, WPF app
- [x] Build setup and CI (build + tests on every push)
- [x] Logging and centralized error handling (core → bridge → UI)
- [x] Unit test projects for the core and the app
- [x] FireStudio as the only name — solution, projects, namespaces, executable, strings and data folders (saved connections move from the old folder on first start)

### Application shell

- [x] Main window shell with dockable panels (AvalonDock) from day one
- [x] Central command system (menus, toolbars, and shortcuts all route through it)
- [x] All UI strings in resource files from the start, so localization is possible later

### Connections

- [x] Connect to a Firebird server (host/port/path/credentials)
- [x] Embedded mode support — open a `.fdb` file directly, no running server needed
- [x] Saved connections / database registration (alias list, like a bookmarks panel)
- [x] Secure credential storage for saved passwords (Windows DPAPI, never plain text)
- [x] Recent connections list
- [x] Multiple simultaneous database connections (tabs or separate windows)

## Phase 1 — Core Browsing & Data Editing

- [x] Database Explorer — object tree for tables, views, stored procedures, functions, packages, triggers, generators/sequences, domains, exceptions, roles, indices
- [x] Table data grid — browse, sort, filter rows
- [x] Inline data editing (insert/update/delete rows) with commit/rollback
- [x] Empty strings in the data grid: clearing a text cell stores `''`, entering and leaving an unmodified `NULL` text cell preserves `NULL`, and `Ctrl+0` (or "Set NULL" in the cell context menu) sets any editable cell to `NULL` (`feature/grid-empty-strings-null`)
- [x] Blob viewer/editor (text, image, binary preview)
- [x] Visual editors for creating/altering objects without hand-writing DDL (`feature/object-editors`)
  - [x] Editor framework: one document per object with its form, a live preview of the DDL it will run, Apply (one transaction, then the explorer folder reloads) and Revert; opened from the explorer (double-click on objects without data, "Edit" on tables and views, "New" on folders); asks before closing with unapplied changes, closes with its connection
  - [x] Generators (sequences): create; change the current value and the increment; description
  - [x] Exceptions: create; change the message; description
  - [x] Domains: create; change the type, the default, the check and NOT NULL; description (the collation only when creating: Firebird cannot change it)
  - [x] Indices: create on a table's columns (unique, descending); activate and deactivate; description
  - [x] Indices: create an expression index (COMPUTED BY); changing an index's key means dropping it and creating it again
  - [x] Views: create and change (CREATE OR ALTER VIEW) with the SELECT in a code box
  - [x] Tables: create; add, change (name, type or domain, default, NOT NULL) and drop columns; primary key; description
  - [x] Tables: column details under the list (description; collation, for new columns only, as Firebird cannot change an existing column's), column order (move up and down, Alt+Up / Alt+Down), and CHECK, UNIQUE and FOREIGN KEY constraints, read by the core and changed by dropping and adding them again (`feature/object-editors-table-details`)
  - [x] Drop an object, from its editor and the explorer (menu or Del), after a confirmation that names it; when Firebird refuses, the reason shows in the object's editor
- [x] Dependencies viewer — what references a given object, and what it depends on: a bottom panel (View > Dependencies, Ctrl+Alt+D, or "Show dependencies" in the explorer menu) that follows the explorer selection, lists Uses and Used by with how each arises (foreign key, domain column, check constraint, computed column, trigger, index, the columns or package routines involved), opens an entry's own dependencies on double-click, and goes Back (`feature/dependencies`)
- [x] Database properties viewer — a read-only document per open database (explorer menu "Properties", File > Database Properties, Alt+Enter): engine (and whether it is the bundled Firebird 3.0 one), server version, ODS, dialect, default character set, owner, creation date, description, GUID and default SQL security (Firebird 4+); file, size and pages, page size and buffers, forced writes, reserve space, read-only, secondary files; access (shutdown mode), nbackup state, replica mode (Firebird 4+), linger; transaction markers and the automatic sweep; Refresh reads them again (`feature/database-properties`)
- [x] Fix: connecting through the Connect dialog never returns the connection — `Connected` is raised while `IsBusy` is still true, so the dialog cancels its own close and the session is left open (reproduced in a test; `fix/connect-dialog`)
- [x] Fix: local Firebird 3.0 databases (ODS 12.0) failed to open with "unsupported on-disk structure … found 12.0, support 13.1" — Firebird 3.0.14's Engine12 now ships next to Firebird 5's Engine13 (with ICU 52 and the VC++ 2010 runtime it needs) and is tried only when Engine13 turns a file down; files are opened as they are, never upgraded; tested with real Firebird 3.0 and 4.0 databases in `tests/fixtures` (`fix/ods12-engine12`)

## Phase 2 — SQL & Development Tools

- [x] SQL editor with syntax highlighting, multiple tabs and simple themes (`feature/sql-editor`)
  - [x] Editor tabs: "New SQL Editor" (Ctrl+N, File menu, the explorer's database menu) opens a tab on the selected database, as many as wanted ("SQL 1 (employee.fdb)"); built on AvalonEdit
  - [x] Firebird SQL highlighting from FireStudio's own lexer (keywords, types and built-in functions, strings including `q'{…}'`, quoted identifiers, numbers, `--` and `/* */` comments, `:parameters`), in the theme's syntax colours (docs/theme.md, section 4), switching live with the theme
  - [x] Editor chrome as in docs/theme.md section 11: JetBrains Mono, line numbers, current line, matching bracket, indent guides, themed selection and search panel (Ctrl+F, F3), Ctrl+/ comments lines, Tab / Shift+Tab indent, auto-indent
  - [x] Files: open (Ctrl+O) and save (Ctrl+S, Save As) `.sql` files; a modified tab shows it and asks before closing
  - [x] Run the selection, or the statement at the caret (Ctrl+Enter, F9), split on `;` outside strings, comments and `BEGIN … END` / `CASE … END`; each run in its own transaction, committed on success
  - [x] Results under the editor: rows in the themed grid (first 1,000, with a note when there are more), "N rows affected" for INSERT/UPDATE/DELETE (the core now reports it), "Statement executed" for DDL, elapsed time; Firebird's error inline, with the caret moved to the line and column it names
  - [x] An editor keeps its text when its database disconnects: Run is disabled ("Not connected") until that database is connected again
  - [x] Quitting asks first when any tab has unsaved SQL, unapplied object changes or uncommitted rows (SQL text is now kept in the session instead, see below)
- [x] Query results grid with export
  - [x] Cancel a running statement: Stop (Ctrl+Break) while a run is going cancels the running statement through Firebird's cancel operation; statements already finished stay committed, the rest do not run, and the summary says how many finished. The SQL editors run on their own connection per database, so Stop never cancels the explorer's or a grid's work, and long queries no longer hold those up (`feature/query-cancel`)
  - [x] Load more rows past the first 1,000, sort and filter results, copy as CSV/TSV/INSERTs: a result with more rows keeps its query open, so Load more (and scrolling to the last row) reads the next 1,000 and Load all reads the rest, exactly where it stopped, and Stop keeps what was loaded; a header click sorts and a filter box narrows the loaded rows; Ctrl+C and the grid's menu copy the selected cells, or every row shown, as TSV, CSV or INSERT statements (`feature/query-results`)
- [x] SQL editor: transaction control — explicit transactions with Commit / Rollback, a pending-transaction indicator, isolation level, and the auto-commit toggle (with the "Production" confirmation from the design system): auto-commit on by default; off, each tab has its own transaction (read committed, snapshot or snapshot table stability) across Runs and Load more until Commit (Ctrl+Alt+Enter) or Roll Back (Ctrl+Alt+Backspace), with an amber "Transaction open · N statements" chip; a failed or stopped statement leaves the transaction and its earlier work; typed COMMIT [RETAIN], ROLLBACK and SET TRANSACTION do the same as the buttons; closing the tab, disconnecting and quitting ask to commit or roll back; a saved connection can be marked production (Connect dialog, explorer menu), which shows a chip and asks before committing (`feature/sql-transactions`)
- [x] SQL editor: connection picker (move a tab to another database), tabs and unsaved drafts restored on restart, query history: the database name in the editor's toolbar lists the explorer's databases (a disconnected saved one is connected first; not while a run or transaction is in progress); every SQL tab comes back after a restart with its text, file, caret and settings, attaching when its database connects, so quitting no longer asks about SQL text; the Query History panel (Ctrl+Alt+H) lists every statement run with its outcome, searchable and filterable to the tab's database, with passwords hidden; double-click inserts it, or open it in a new tab (`feature/sql-editor-sessions`)
- [x] SQL editor: syntax check as you type (Firebird prepares the statement; errors as squiggles), SQL formatter, editor font size and zoom in Preferences: a checker connection per database prepares each statement without running it, and problems show as squiggles with the message on hover, F8 / Shift+F8 and a problems chip (`feature/sql-check`); Format (Ctrl+Shift+F, Query menu) lays out the selection or the whole text (clauses on their own lines, joins, AND / OR and PSQL blocks indented, keywords in the case Preferences chose), keeps strings, comments and SET TERM as written, and leaves the text alone if the result would not lex the same; the font size comes from Preferences and each tab zooms from it (Ctrl+wheel, Ctrl+Plus / Minus, Ctrl+0), kept in the session (`feature/sql-format-zoom`)
- [x] Autocomplete / code completion for table, column, and procedure names (`feature/sql-autocomplete`)
  - [x] Core: `get_schema_outline` — every table and view with its columns and types, procedures (selectable or not) and functions with their parameters, package members included, and the packages, in a few bulk queries
  - [x] Bridge and session: `GetSchemaOutline` / `GetSchemaOutlineAsync`, in `FakeSession` too
  - [x] A schema cache per open database, loaded once on first use, and a "schema changed" signal raised by object editors (Apply, drop) and by DDL run in a SQL tab, which empties the cache and reloads the explorer's open folders
  - [x] Completion logic: what fits at the caret — tables, views and selectable procedures after FROM / JOIN / UPDATE / INTO; columns after `alias.` or `table.`; package routines after `package.`; procedures after EXECUTE PROCEDURE; otherwise the columns of the statement's tables, then functions and keywords; mixed-case names quoted
  - [x] Completion popup in the SQL editor: Ctrl+Space, or by itself after `.` and while typing a name; object icons, the column type or routine signature; themed for Merlot and Linen
  - [x] Preferences: "Suggest completions as you type"
- [x] Visual query builder (drag tables in, build joins visually) (`feature/query-builder`)
  - [x] Primary and foreign keys of the whole database in the schema outline (core → bridge → session)
  - [x] Query model and SQL generation: tables with aliases, joins from foreign keys, output columns, aggregates and GROUP BY, criteria, sort, DISTINCT and FIRST
  - [x] Query Builder tab: New Query Builder (Ctrl+Shift+N, File menu, the explorer's database menu), Open in Query Builder on tables and views, live SQL, Run and Open in SQL Editor through a SQL tab
  - [x] Canvas: table cards moved by their header, join lines with their kind (inner, left, right, full), joins made by dragging one column onto another, tables dragged in from the explorer or the builder's own list; themed for Merlot and Linen
  - [x] Builder tabs restored after a restart, like SQL tabs
- [x] Script executive — run multi-statement DDL/DML scripts as a unit
  - [x] Core: Firebird's error codes (GDS codes, SQLCODE, SQLSTATE) and statement type through every layer, DDL in its own transaction (isql's AUTODDL), creating a database with its own default character set; the engine behaviour scripts rely on measured on Engine13 and Engine12 (`feature/script-core`)
  - [x] Engine: isql commands carried out or noted, three transaction modes, on-error policies (pause, stop, continue, ignore harmless errors), INPUT, CREATE DATABASE / CONNECT / DROP DATABASE, streaming reader; the SQL editor's Run goes through the engine (`feature/script-engine`)
  - [x] SQL editor: Run Script (F5), Run from Caret, Continue, script options, Results tabs and the Log, pause banner, gutter marks, progress (`feature/script-editor`)
  - [x] Run Script File: large files streamed from disk, encoding detection, OUTPUT, benchmark (`feature/script-files`)
- [x] Stored procedure & trigger editor with syntax highlighting (`feature/procedure-trigger-editor`): structured parameter/event forms + PSQL body editor (`SqlTextEditor` with highlighting, search, `Ctrl+Space` completion including `NEW.`/`OLD.` trigger columns, font size & zoom, error jump on Apply failure) and live DDL preview for standalone procedures and DML/Database/DDL triggers
- [x] Stored procedure/trigger debugger — breakpoints, step-through, variable inspection
  - Verification completed: manual UI walkthrough on embedded Firebird 3 and 5, remote Firebird 5 tests,
    and `firebird.conf` timeout and Firebird 4 profile checks.
- [x] Execution plan viewer/analyzer (`feature/execution-plan-viewer`). Query → Explain Plan shows copyable detailed and compact Firebird plans and counts full table scans, index operations and full index scans. Verified on embedded Firebird 3 and 5.

## Design system & UI

The [Weightless design roadmap](redesign-roadmap.md#4-ordered-tasks) records the completed redesign. The design specification is [theme.md](theme.md), and the theming implementation is documented in [architecture.md](architecture.md#theming).

**Order.** First the pieces that change how screens are built, then the object editors, then the polish:

1. Bundled fonts and the icon system — done
2. Island docking and the custom title bar (the riskiest part, so it goes early) — done
3. Data grid restyle — after it, Merlot becomes the default theme — done
4. Object editors (Phase 1), already on the final design — done
5. Weightless and Phoenix rollout — done. Additional UI enhancements below remain in the backlog.

New screens get the later polish for free: the theme rule tests make them use the tokens and base styles.

### Foundation

- [x] Design tokens — palette, type scale and metrics in `Theming/`, used through `DynamicResource`
- [x] Every hard-coded colour, font and size in views and code replaced with tokens
- [x] Theme service — swaps the palette at runtime
- [x] AvalonDock colours driven by the same palette
- [x] Rule tests — fail on colour or font literals, unknown resource keys, or view styles that skip the theme's base style
- [x] Design direction — decided in [theme.md](theme.md)

### Tokens and assets

- [x] `design-tokens.json` as the single source, generating the `Theming/` XAML (`Palettes/*.xaml`, `Metrics.xaml`; `Typography.xaml` stays hand-written because of its pack-URI fonts) *[Done: `feature/design-tokens`]*; the website CSS writer comes with the website
- [x] Merlot and Linen palettes, new surface/border/accent/tooltip keys, shape and size tokens
- [x] Bundled fonts: Inter (Regular, Medium, SemiBold), Inter Display, JetBrains Mono, with their OFL licences in `third_party/`
- [x] Line height 1.4 for multi-line body text (`codex/paragraph-typography`): the shared `Text.Paragraph` style with block line stacking is used by the first-launch welcome messages. Verified that single-line text keeps its natural line height.
- [x] Icon system (`feature/fonts-icons`)
  - [x] Lucide SVGs converted to `Icons.xaml` geometries by `eng/generate-icons.ps1`, an `Icon` control, an icon sheet in the gallery
  - [x] Icons in use: explorer tree with object-type tints and folders, explorer context menus, buttons in the data grid bar and the dialogs (`ButtonIcon.Glyph`)
- [x] Motion tokens and transitions (`feature/motion-and-placeholders`)
  - [x] Tokens in `Theming/MotionTokens.cs`, exposed by `Theming/Motion.xaml`: `Motion.Fast`/`Normal`/`Slow`/`Dialog`/`Shimmer`/`Glow`, and `Easing.Standard`/`Exit` as docs/theme.md's cubic-bezier curves (`CubicBezierEase`)
  - [x] State changes animated through visual states (`MotionVisualStateManager`): toggle knob, tree chevron, tab line, activity bar indicator, input focus ring. The first state shows without a transition; `TemplateMotionTests` check both
  - [x] Dialog entrance (`Window.Dialog`: scale 0.97 → 1 + fade, 160 ms) on the Connect, blob editor, Preferences and choice dialogs
  - [x] Reduced motion (`SystemParameters.ClientAreaAnimation` off, followed live by `MotionSettings`) snaps every state, skips the entrances and stops the progress bar shimmer
  - Hover and colour changes stay instant on purpose: animating brushes would fight the live palette swap

### Theme collection

The fifteen collection themes (Obsidian, Nocturne, Nord, Evergreen, Ember, Amethyst, Abyss, Graphite, Sakura, Sovereign; light: Sandstone, Porcelain, Rosewater, Sage, Champagne) are described in [theme-collection.md](theme-collection.md), with the token structure they share. **All collection steps are now implemented:** Preferences > Appearance offers the collection themes alongside Merlot and Linen; the picker and token pipeline are in, and each theme is a JSON entry (see docs/theme.md section 4).

- [x] 1. Prerequisites *[Done: `feature/design-tokens`]*: `design-tokens.json` as the single source (the item in Tokens and assets), so a theme is one set of values rather than a hand-written palette file; a test that checks text/background contrast (WCAG AA) for every palette, including selection, disabled and syntax colours; the Preferences theme picker as a list with a swatch per theme (the chosen theme is already saved in `settings.json`). Merlot and Linen come out of the tokens with every colour they had (only the comment colour moved a shade, to reach AA)
- [x] 2. The four themes the collection highlights, one dark and one light first so the picker shows the range: Obsidian (everyday dark), Champagne (premium light), then Evergreen and Nocturne *[Done: `feature/themes-highlighted`]*
- [x] 3. Darks closest to the existing keys: Graphite, Abyss, Nord *[Done: `feature/themes-cool-darks`]*
- [x] 4. The other darks: Ember, Amethyst, Sovereign, Sakura *[Done: `feature/themes-warm-darks`]*
- [x] 5. The other lights: Porcelain, Sandstone, Sage, Rosewater *[Done: `feature/themes-light-rest`]*
- [x] 6. The second part of the collection, ten distinct accessible themes (dark: Carbon, Onyx, Crimson, Espresso, Solstice; light: Paper, Lilac, Aqua, Glacier, Olive), outlined in [theme-collection-accessible.md](theme-collection-accessible.md) *[Done: `feature/themes-accessible`]*

Each step maps the collection's values onto the real keys (docs/theme.md section 4; the draft's token names differ), renders the control gallery, SQL editor and data grid in every new theme, and passes the contrast test.

### Controls

- [x] Control templates from the tokens (`feature/control-templates`)
  - [x] Merlot and Linen palettes and shape/size tokens they need (the "Merlot and Linen palettes" item in Tokens and assets)
  - [x] Control gallery — renders every control in both themes, to review them and to catch template errors in tests
  - [x] Buttons — secondary (default), primary, ghost, danger; default buttons in dialogs look primary
  - [x] Text inputs, password box and dropdown
  - [x] Checkbox, radio button and toggle
  - [x] Menus, context menus and tooltips
  - [x] Scrollbars
  - [x] Tabs, tree, list, progress bar and status bar
  - [x] Keyboard focus ring
- [x] Placeholder text in empty inputs (`Theming/Placeholder.cs` attached property; WPF has none), for filter and search inputs
- [ ] Editable dropdown (only the non-editable one is styled), when a screen first needs one

### Data grid

- [x] Data grid restyle (`feature/data-grid`, docs/theme.md section 10)
  - [x] Grid templates in the theme: 28 px rows with a subtle bottom line and no zebra, quiet header with resize lines only in it, thin scrollbars, selection on Surface.Selection, current cell with a 2 px accent border
  - [x] Row numbers (44 px column, tabular figures) and staged edits: a very subtle background, a 3 px side mark and an icon in the row number column (pencil, plus, minus); deleted rows struck through
  - [x] Values: "NULL" as small muted text (an empty string stays empty), BLOBs as a "BLOB · 12 KB" chip, tabular figures, the theme's cell editor
  - [x] Column headers: data type icon, key icon on primary key columns, full type in the tooltip
  - [x] Foreign key columns through the layers (core → bridge → session), shown with a link icon in the header
  - [x] A render test of the real grid in both themes, with NULLs, BLOBs and every staged-edit state
- [x] Merlot as the default theme — once the control templates, the data grid restyle and the island docking are done (until then the dark palette would sit on light, unstyled controls); the last step of `feature/data-grid`
- Empty strings and `NULL` in the grid are now distinct in [Phase 1](#phase-1--core-browsing--data-editing) (`feature/grid-empty-strings-null`)

### Shell

- [x] Motion levels: an Animations slider (None, Low, Medium, High) with press scale, toggle overshoot, toast, tab and page entrances, staggered list and tree reveals, card hover lift and smooth Explorer scrolling, all tiered and tested (`feat/motion-levels`)
  - [ ] Not done yet: a sliding list-selection highlight, skeleton loaders while the Explorer loads, toast exit and re-stack animation, and a hands-on check of the motion in the running app
- [x] Island docking and the custom title bar (`feature/islands-titlebar`)
  - [x] Theme preview for development: `FIRESTUDIO_THEME=Merlot` (or `Linen`) picks the palette at startup; since Preferences exist it shows a theme for that session only, without saving it
  - [x] Custom title bar (`WindowChrome`, 40 px): logo, integrated menu, active connection chip, window buttons with Windows 11 Snap Layouts; resizing, maximising and DPI as with the standard frame
  - [x] Island layout — a custom AvalonDock theme that draws docked panes as rounded islands on the canvas, with editor-style document tabs and quiet tool window headers; the output panel gets its own island at the bottom
  - [x] Docking indicators while dragging a panel in the palette's colours (drop zone in the accent at 16 %); the shapes are still VS2013's
  - [x] Activity bar (44 px) on the left to show and hide the side and bottom panels
- [x] Activity bar: add missing `history` (`Icon.Clock`) trigger so Query History shows its icon
- [x] Preferences gear at the bottom of the activity bar (bottom left, as in VS Code): a ghost icon button (`Icon.Settings`, tooltip "Preferences (Ctrl+,)") pinned below the panel toggles, running the `tools.preferences` command. Tools > Preferences leaves the menu (the Tools menu is gone, it had no other item); Ctrl+, stays, and the command palette will find it. The welcome page's shortcut list keeps its wording *[Done: `feature/preferences-gear`]*
- [x] Dialogs draw their own title bar in the palette (`Window.Dialog`), dark in Merlot instead of Windows' light one (known-bugs #9)
- [x] Themed confirmations: route `DialogService.Confirm` through `ChoiceDialog` instead of OS `MessageBox.Show`
- [x] Panes and splitters: a secondary area of a document (SQL results, the object editor's DDL preview, the query builder's lower tabs) is a framed card under a splitter with an always-visible handle (known-bugs #5, `fix/sql-results-pane`)
- [x] Document tabs: an icon for the document type, and a dot instead of the close button while the document has unsaved changes (e.g. staged edits in the data grid)
- [x] Own shapes for the docking indicators (rounded cards with Lucide-style glyphs and a rounded centre plate, `Docking.xaml`); rendered and template-tested
  - [ ] Check by hand while dragging a panel
- [x] Status bar with connection, transaction and query information (incremental: active connection + open transaction state first; cursor/query telemetry later)
  - [x] Active connection and open transaction state in the status bar
  - [x] Cursor and query telemetry
- [x] Command palette (Ctrl+K, Ctrl+Shift+P) over the command registry, with fuzzy search of commands, objects, saved connections and recent databases; brings the search pill in the centre of the title bar (`feature/command-palette`)
- [x] Toast notifications (`IToastService` + bottom-right overlay stack above status bar, max 3 stacked, 5 s auto-dismiss except errors) for background events (`feature/shell-toasts-mru-tabs`)
- [ ] Overlay dialogs for short dialogs (scrim + scale/fade in `MainWindow` overlay host)

### Screens and dialogs

- [x] Welcome page redesign — hero greeting, slow drifting burgundy glow (off with reduced motion), primary/secondary large buttons (Connect, Open .fdb), saved connections as cards, recent databases, keyboard shortcuts
- [x] Connect and blob editor dialogs on the new components (placeholder inputs, dialog entrance motion)
  - [x] Dialog entrance (`Window.Dialog`)
  - [x] Placeholder inputs where a field needs a hint
- [x] Connection colours and the "Production" flag (warning chip, confirmation before Commit; optional colour tag in Connect dialog and Explorer menu, shown on Explorer and title-bar dots, `feature/shell-polish-colors-drop-tabs`)
- The license panel and the free trial on the welcome page: see [Licensing](#licensing) under Release

### Preferences

- [x] Settings store and Preferences — theme (Merlot / Linen / Follow Windows), ligatures, zebra rows, folded menu
  - [x] `settings.json` (`SettingsStore`) and the Preferences dialog (opened from the activity bar's gear, or Ctrl+,): theme (Merlot / Linen), SQL editor font size, check SQL as you type, keyword case for Format; every change applies at once (`feature/preferences`)
  - [x] Zebra rows (`codex/zebra-rows`): optional alternating row colors in Preferences, applied live to themed grids while preserving selection and staged-edit colors.
  - [x] Ligatures (`codex/code-ligatures`): Preferences enables font ligatures in code editors and code-font controls. The SQL editor applies typography to rendered runs and keeps adjacent operator characters together. Verified actual Fira Code glyph changes, unchanged source text, and live toggling.
  - [x] Follow Windows theme (`codex/follow-windows-theme`): Preferences follows Windows' app light/dark setting live (Forge in dark mode, Ignition in light mode), disables manual and custom theme controls while active, and restores the saved built-in or custom theme when turned off.
  - [x] Folded menu (`feature/quick-wins-pack`)

## Phase 3 — Schema & Metadata Tools

- [x] Extract metadata (`feature/extract-metadata`) — Explorer previews database or single-object Firebird DDL and saves a UTF-8 script. Verified on embedded Firebird 3 and 5.
- [x] Search in metadata (`feature/search-metadata`) — Explorer searches user object names, comments and definitions and reveals the matching object. Verified on embedded Firebird 3 and 5.
- [x] Copy object DDL to clipboard (`feature/copy-object-ddl`) — the object metadata preview copies the complete script it shows and saves.
- [x] **Database comparer** (`feature/database-comparer`) — diff schema between two open databases across all 11 object types (domains, sequences, exceptions, roles, tables, indices, views, functions, procedures, packages, triggers), inspect side-by-side DDL, toggle options/object selection, and generate a dependency-ordered sync script that opens in a SQL editor, copies, or saves. Verified with round-trip sync tests on embedded Firebird 3 and 5.
- [x] Table data comparer — compare rows in two persistent user tables within or across databases, match by shared primary-key columns or a custom key, and inspect side-by-side values for each difference. Verified with embedded Firebird 3 and 5 integration tests.
- [x] HTML/PDF database documentation generator — preview a linked schema reference from the File menu or the Explorer database menu, refresh it, and save standalone HTML or PDF. The report includes table definitions, foreign-key links, comments, and object SQL. Verified with embedded Firebird 3 and 5 and a multi-page WebView2 PDF export.
- [x] Database designer / ER diagram — reverse-engineer tables and foreign keys, arrange cards, zoom, inspect composite and self-referencing links, open table editors and add or remove relationships. Verified with embedded Firebird 3 and 5 and Forge and Ignition snapshots.

## Phase 4 — Administration

- [x] User manager — create, edit, activate or disable, reset passwords and drop accounts with Firebird's user-management plugin. Verified on an isolated Firebird 5 server.
- [x] Grant/permissions manager — grant and revoke object, column, DDL and membership privileges. Inspect direct grants, role paths and PUBLIC in the table or access diagram. Verified on embedded Firebird 3 and 5 and an isolated Firebird 5 server.
- [x] Role editor — create and drop roles, edit comments and supported system privileges, and inspect members. Verified on embedded Firebird 3 and 5.
- [x] Backup/restore — run bundled `gbak` with live output and a schema-only backup option. Verified by restoring backups from embedded Firebird 3 and 5.
- [x] Database validation & repair — read-only validation and confirmed repair using the matching `gfix`.
- [x] Database shutdown / bring online — graceful or forced shutdown and an offline maintenance tab that can bring the database online. Verified on embedded Firebird 3 and 5.
- [x] Secondary files manager — list and add database files with page allocations. Verified on a temporary Firebird 5 database.
- [x] Server properties/log viewer — query the Firebird Services Manager. Verified on an isolated Firebird 5 server.
- [x] Firebird instance manager — enumerate local installations and Windows services, display versions and status, and start or stop services through Windows. Live service start and stop require an administrative smoke test.

## Phase 5 — Monitoring & Performance

- [x] Active transaction monitor — inspect open transactions from Tools or Explorer, with manual refresh and optional polling. Verified on embedded Firebird 3 and 5, with login visibility checked on an isolated Firebird 5 server.
- [x] SQL monitor — see live queries hitting the database in real time (`feature/sql-monitor`): Tools > SQL Monitor and the Explorer database menu open one tab per connection that lists the running and stalled statements of other attachments (idle prepared ones on request) with user, transaction, start time, elapsed time and SQL, and shows the selected statement's text in full; manual refresh and opt-in five-second polling. Verified on embedded Firebird 3 and 5 by sampling a running statement on a second attachment. It samples `MON$STATEMENTS`, so a statement that finishes between two refreshes is not seen
  - [x] SQL Monitor's Live events tab captures statements that start and finish between snapshots. Verified with the Firebird 5 embedded engine.
- [x] Database statistics (page usage, fragmentation, record versions) (`feature/phase-5-monitoring-statistics`): Tools > Database Statistics and the Explorer database menu open one tab per connection with the live counters (page size and allocated pages, the transaction horizon and its gaps, cumulative I/O and record counters, from `MON$DATABASE`, `MON$IO_STATS` and `MON$RECORD_STATS`) and an on-demand physical report (gstat through `fbsvcmgr action_db_stats`: page fill, fragments and record versions per table, depth, nodes and duplicates per index, and the raw text), cancellable. Verified on embedded Firebird 3 and 5
  - [x] Verified the physical report and its inline permission error on isolated Firebird 3 and 5 servers.
- [x] Index selectivity recompute (`feature/phase-5-monitoring-indexes`): Tools > Index Statistics and the Explorer database menu list every user index with its columns, state, stored selectivity and the distinct keys it implies; recompute one index or all active ones with `SET STATISTICS INDEX` in one transaction, reread after commit, Firebird's error (permissions) inline. Verified on embedded Firebird 3 and 5 with a stale index
- [x] Index usage/analysis (`feature/phase-5-monitoring-indexes`, `feature/phase-5-monitoring-trace`): the Index Statistics tab marks the indexes in the plan of any statement the user checks, and in the plans of the trace viewer's statement events; an index no plan has shown reads "No usage observed", never "unused". Verified on embedded Firebird 3 (checked statements) and 5 (checked statements and trace)
- [x] Stored procedure/trigger/view analyzer — flag unused or problematic code (`feature/phase-5-monitoring-analyzer`): Tools > Code Analyzer and the Explorer database menu list inactive triggers, objects Firebird marks invalid (`RDB$VALID_BLR` 0) and procedures, functions and views nothing in the database depends on, each with its evidence and an Open object route to its editor; a banner says callers outside the database and dynamic SQL are invisible. Verified on embedded Firebird 3 and 5 (the invalid-code query runs there, but no real invalid object was produced, so that finding is tested on fakes only)
  - [x] On refresh, successful trace events for standalone procedures and functions suppress their no-known-callers finding. Verified with the Firebird 5 embedded engine, with connection isolation and schema change coverage.
- [x] Trace/audit log viewer (via Firebird's trace API) (`feature/phase-5-monitoring-trace`): Tools > Trace Viewer and the Explorer database menu open one tab per connection that starts a user trace of that database through the bundled `fbsvcmgr` (`action_trace_start`; statement start and finish with plans, and errors), lists the events in a list bounded to 2,000 with a filter and the raw text of the selected one, and stops by ending the utility, which releases the session on the server (also on closing the tab, disconnecting and quitting). Events the parser does not understand keep their raw text; nothing from a trace is written to the application log. `fbtrace.dll` now ships in `plugins\`. Verified on embedded Firebird 5: a known statement on a second connection is captured with its start, finish, duration and plan
  - Known limits, shown in the tab: local ODS 12.0 files (opened by the bundled Firebird 3.0 engine) produce no statement events with either version's trace plugin, and a connection that was already open when the trace started can show only part of its first statement
  - [x] Verified on isolated Firebird 3 and 5 servers. SYSDBA saw both users' statements, the regular login saw its own statements, and Firebird rejected an attempt by the regular login to stop SYSDBA's trace. The tests also caught and verified a fix for hyphens in the trace database filter.
  - [x] The SQL Monitor's Live events tab uses the same trace controls, bounded event list and detail view.

## Phase 6 — Import / Export / Reporting release 1.1

- [x] CSV export (per table or per query result) — Table Data streams all committed rows matching the applied filter, and the SQL editor exports the displayed rows of the selected result tab. The destination is replaced after a successful write (`codex/roadmap-csv-export`).
- [x] CSV data import
  - [x] Table Data imports CSV in a transaction, matching the first record to destination columns (`codex/csv-table-import`).

## Phase 7 — Quality of Life

What turns a working client into one people keep open all day. Reorder, cut, or move lower-priority items to [After 1.0](#after-10) as needed; items that depend on other work, or whose feasibility is still to be checked, say so.

### Planned from the start release 1.1

- [x] Custom theme maker — Preferences opens a visual editor with live application and SQL previews, a colour wheel, HEX/RGB and channel sliders, seven editable seed colours plus nine SQL syntax roles, any built-in starter, undo, reset, comparison and temporary application-wide preview. Built-in contrast checks gate saving.
- [x] UI localization support (`feature/spanish-localization`): `Strings.resx` is the English text and `Strings.es.resx` the Spanish one (a satellite assembly, same 1,528 keys). `AppLocalization.Apply` sets the culture and `Strings.Culture` at startup and when the language setting changes. `LocalizationTests` fail on a key missing from either file, a key only in one, different `{0}` placeholders, an empty Spanish text, a key no code uses, and check that the Spanish satellite loads. Removed 12 strings nothing used. Open: the language applies to windows opened after the change (a restart makes all of them follow), strings built in C# outside `Strings` were not hunted down, and a native speaker has not reviewed the Spanish. Original goal: Spanish first, to prove the pipeline; dates, numbers and sorting follow the culture; a test that fails on a missing or unused key

### Finding and moving around

- [x] Explorer filter box: type to narrow the tree by object name, keeping matching parents expanded (`feature/explorer-filter-generate-hover`)
- [x] Favourites: pin objects and saved queries at the top of the explorer, per database (`feature/param-info-favourites-session-restore`: `ExplorerFavouritesStore` in `explorer-favourites.json`, `FavouritesFolderNode` / `FavouriteQueryNode`, pin/unpin context menus, Open/Run on target database, filter support; verified by `ExplorerFavouritesTests`)
- [x] Quick open (Ctrl+P): jump to any table, view, procedure or other object in connected databases, sharing its index with the command palette (`feature/command-palette`)
- [ ] Recently opened objects (explorer and welcome page)
- [x] Reveal in Explorer — select the object shown in the active editor, data grid, PSQL source viewer or ER diagram.
- [x] Go to definition (Ctrl+click, F12) on a table, view, procedure or function name in the SQL and PSQL editors opens its editor (`feature/sql-symbol-navigation`)
- [x] Find usages: show what references the object under the caret (reusing the Dependencies data; `Shift+F12` or editor context menu, `feature/sql-symbol-navigation`)
- [x] Hover info in editors: column types, routine signatures, domain definitions (`SqlHoverInfo` for tables, views, procedures, functions and packages, `feature/explorer-filter-generate-hover`)
- [x] Parameter info popup while typing a routine call (`feature/param-info-favourites-session-restore`: `SqlParameterInfo` + themed `InsightWindow` triggered on `(`, `,`, auto-closed `(`, and `Ctrl+Shift+Space`, highlighting the active parameter; verified by `SqlParameterInfoTests`)
- [ ] Outline panel for long scripts and PSQL bodies (declarations, blocks, labels); depends on the PSQL parser from the debugger
- [x] Go to line (Ctrl+G) and editor bookmarks (`codex/editor-navigation`): Ctrl+F2 toggles a visible line bookmark, F2/Shift+F2 navigate forwards/backwards with wraparound, and the SQL editor session restores bookmarks. Verified line validation, edit tracking, view recreation and session restoration.
- [x] Find and replace across all open tabs, with regular expressions (`feature/param-info-favourites-session-restore`: `FindInTabsEngine` + bottom `FindInTabsViewModel`/`FindInTabsView` (`Ctrl+Shift+H`) across open SQL tabs, PSQL procedure/trigger/function/package/view editors, and read-only PSQL source tabs, with match-case, whole-word, regex capture groups, jump-to-span, single replace, and confirmed replace-all; verified by `FindInTabsTests`)

### Tabs and windows

- [x] Reopen closed tab (Ctrl+Shift+T) and most-recently-used tab switcher (Ctrl+Tab) (`feature/shell-toasts-mru-tabs`)
- [x] Pin tabs; Close Others and Close to the Right (`codex/pinned-tabs`): pin/unpin from the tab context menu, move pinned tabs left within their pane, show a pin glyph and protect pinned documents during bulk close. SQL and query-builder pin states survive session restoration. The existing bulk-close actions remain available.
- [x] Restore object editors and table data grids after a restart, as SQL and query builder tabs already are (`feature/param-info-favourites-session-restore`: `WorkspaceSessionStore` in `workspace-tabs.json` and `PendingWorkspaceTabViewModel` placeholders that reattach when their database connects, preserving filter/sort/pin and `--safe-mode`; verified by `WorkspaceSessionRestoreTests`)
- [ ] Floating documents on a second monitor, restored with the layout (verify AvalonDock support)
- [x] Focus mode: maximize the active document, hiding side/bottom panels (F11), and restore (`view.focusMode`)
- [x] Open files dropped on the window (`.sql`, `.fdb`) and passed on the command line (`FireStudio.exe file.fdb`), with optional `.fdb` and `.sql` file associations in the installer (`eng/installer/FireStudio.iss`; the script compiles)
  - [ ] Install once and double-click a `.fdb` and a `.sql` file to check the associations; the MSIX package has none yet
- [x] Single-instance mode: opening a file while FireStudio is already running opens it in the existing window (`feature/editor-shell-grid-polish`)

### SQL editor

- [x] Prompt for `:name` parameters when a statement has them, remembering the last values (`feature/sql-safety-and-params`)
- [x] Safety checks before Run: warn on UPDATE or DELETE without WHERE (with a preference to disable); stricter confirmation on production connections (`feature/sql-safety-and-params`)
- [x] Code folding for `BEGIN … END`, `CASE`, comments and multi-line statements (`feature/editor-shell-grid-polish`)
- [x] Auto-close brackets and quotes (`feature/quick-wins-pack`); optional live keyword casing as you type (`feature/editor-shell-grid-polish`)
- [x] Multi-cursor and column/box selection (`codex/multi-cursor`): independent cursors and occurrence selection in editable SQL and PSQL, simultaneous typing, paste, deletion, navigation, indentation and comments with one undo step per edit, cursor count in the status bar, and AvalonEdit's rectangular selection. SQL execution uses the primary caret while multiple cursors are active. Verified with the relevant editor and localization tests.
- [x] Line tools (`codex/editor-line-tools`): duplicate, move up/down, join, sort, uppercase and lowercase from the shared editor context menu. Commands preserve line delimiters and update bookmarks, with each text change undoable in one step. Verified with focused editor tests.
- [x] Word wrap, show whitespace, and file encoding / line-ending indicators in the status bar (`codex/editor-display-options`): Preferences controls wrapping and visible spaces, tabs and line breaks. SQL tabs report the current encoding, byte order mark and CRLF, LF, CR, mixed or absent line endings. Settings persistence, live updates and status binding are verified.
- [x] Pin a Results tab so the next Run does not replace it, and compare two result sets
- [x] Drag a table or object from the explorer into the editor to insert its name (`feature/quick-wins-pack`)
- [x] Generate statements from an object: `SELECT`, `INSERT`, `UPDATE`, `DELETE` and `EXECUTE PROCEDURE` templates from the explorer context menu into a new tab (`feature/explorer-filter-generate-hover`)
- [ ] User-configurable templates for new objects (starter bodies, naming conventions)
- [x] Compare / diff two open SQL tabs or object definitions side by side (`feature/object-history-sql-diff`)

### Data grid

- [x] Show/hide, reorder and freeze columns; column widths remembered per table
- [x] Find in grid (Ctrl+F) and "filter by this value" from a cell's context menu (`feature/data-grid-find-filter-aggregates`)
- [x] Record (form) view for wide tables (`feature/editor-shell-grid-polish`)
- [x] Inline value inspector / quick preview pane (pretty-printed JSON, XML, long text) without opening the modal BLOB dialog
- [x] Follow a foreign key: jump to the referenced row (`F12` or cell context menu), and list rows referencing the current row (`Referencing rows` submenu) (`feature/follow-foreign-key`)
- [x] Live selection aggregates (sum, average, min, max, count) in the status bar (`feature/data-grid-find-filter-aggregates`)
- [x] Paste rows copied from a spreadsheet (TSV) as new staged rows
- [x] Duplicate a row; undo and redo of staged edits
- [x] Display formats in Preferences (dates, decimal and thousands separators) (`feature/dba-settings-pack`)
- [x] On-demand table row count — Count rows in the Explorer table menu writes a fresh count to Output.

### Safety nets

- [x] Local object version history: snapshot a procedure, trigger or view source on every Apply, with diff and restore (`feature/object-history-sql-diff`)
- [x] Drop safety (`codex/drop-ddl-safety`): object drop confirmation offers Copy DDL and Drop, using the existing single-object metadata extractor. Extraction or clipboard failure leaves the object intact. Cancel, concurrent requests and disconnect during extraction are covered by tests.
- [x] Extra confirmation for `DROP` and bulk `DELETE` on production connections, beyond the existing commit confirmation (`feature/sql-safety-and-params`)
- [x] Notify when a long run finishes while the window is unfocused (taskbar flash exists; pair with a toast once toasts exist) (`feature/shell-toasts-mru-tabs`)
- [x] Safe-mode startup flag (`--safe-mode`, `codex/safe-mode`): opens the default workspace without restoring tabs or auto-reconnecting, protects the saved SQL and query-builder sessions from being overwritten, and prompts before discarding new unsaved work. The status bar indicates safe mode.

### Settings and personalisation Release 1.1

- [x] Add welcome window on first startup that says: 

Hi, I'm the developer behind FireStudio. It's a small, independent project, and it means a lot that you're trying it.
If something breaks, feels wrong or is missing, tell me. Your feedback decides what I build next. Write to contact@easystems.pro or visit easystems.pro. Your 14-day free trial runs from the first time you open the app, feel free to ask for a free non-commercial license on easystems.pro.


Hola, soy el desarrollador de FireStudio. Es un proyecto pequeño e independiente, y me alegra mucho que lo pruebes.
Si algo falla, no te convence o tienes alguna sugerencia, avisame. Tus comentarios deciden lo que construyo después. Escríbeme a contact@easystems.pro o visita easystems.pro. Tu prueba gratuita de 14 días cuenta desde la primera vez que abres la aplicación.


- [x] Keymap presets (FireStudio, IBExpert-like, VS Code-like) and conflict detection in the shortcut editor
- [x] Startup behaviour setting: restore last session, open welcome page, or auto-reconnect selected connections
- [x] Portable mode — a `FireStudio.portable` marker beside the executable routes user data and logs to a sibling `FireStudioData` directory (`codex/portable-mode`).
- [x] Translate app to spanish and add a setting to change between english and spanish (Preferences > Language: English or Español, `AppSettings.Language`, saved in `settings.json`; `feature/spanish-localization`) 

### Accessibility

- [ ] Full keyboard navigation across all screens; automated test checking focus order and tab stops on main views
- [ ] Screen-reader names (`AutomationProperties`) on interactive controls, verified by a test
- [ ] Follow Windows text scaling cleanly (high contrast stays in [After 1.0](#after-10))

## Various release 1.1

What it takes to ship FireStudio to other people; needed for 1.0, and the first items already for a 0.x preview.

- [x] Version numbering and a changelog
  - [x] The product version lives in `FireStudio.App.csproj` (`0.9.0-beta`: exe properties, installer, update check); the native core is `1.0.0`
  - [x] Show the product version in the app (`FireStudio v1.1.1` in the status bar, Welcome page and Launcher; `feature/product-version-display`)
  - [x] Maintain a user-facing changelog for the release branch ([FireStudio 1.1 release notes](release-notes-1.1.md))
- [x] Windows x64 installer that ships the Firebird runtime, with uninstall and a Start menu entry (Inno Setup `.exe` and Microsoft Store package)
  - [x] Beta installer: Inno Setup `.exe` made by `eng\package-installer.ps1` (unsigned). The C++/CLI bridge cannot be published self-contained (NETSDK1121), so it runs on the .NET 10 Desktop Runtime, which the installer bundles and installs when missing, plus the Visual C++ runtime copied next to the exe. Verified: install, start and the Firebird client loading on this machine; not yet on a clean PC, and the upgrade path and repair are untested
  - [x] Microsoft Store package (MSIX, `feature/msix-store-package`): `eng\package-msix.ps1` builds `FireStudio_<version>_x64.msix` (113 MB, with the .NET runtime inside, unsigned because the Store signs it) and `makeappx` accepts it; a packaged app skips its own update check (`AppPackage.IsPackaged`). Submitted in Partner Center, certified and signed by the Store, and published on 2026-12-17 (reported by the owner; the website links to the listing). The package first submitted was built as 0.9.1.0 (from app version 0.9.1-beta; `Get-AppxPackage` on the dev PC shows `Version 0.9.1.0`, `SignatureKind: Store`). The app version is now 1.0.0 (`fix/version-1-0`, 2026-12-17, owner's decision: the Store release is 1.0), so the next package is 1.0.0.0, which the Store accepts as higher. Not done: building and submitting that package Verified here: build, `makeappx`, the unit tests, and that the staged folder runs with no .NET installed (its runtime modules load from the folder, not from the PC). Not recorded: a run from the installed package on a clean PC, and the Windows App Certification Kit result
  - [x] Taskbar icon without the accent-colour plate (`fix/msix-taskbar-icon`, `codex/fix-msix-resource-index`): the package includes transparent target-size assets and `resources.pri` so Windows can select the unplated candidates. The installed 1.1.0.0 Store package lacked the resource index. Verified on 2026-12-18 with a separate locally installed MSIX using the same icon assets and manifest references; the owner confirmed the accent-color square was gone. The production package builds and validates the icon candidates before packing.
- [x] App icon in the installer, the taskbar and the window
  - [x] The exe and the windows carry the icon: Explorer, the taskbar, Task Manager, Alt+Tab (`fix/app-icon`)
  - [x] The new filled-flame logo (`FireStudioLogo.png`) is the exe, taskbar, installer and Microsoft Store icon ([logo files](branding.md))
- [x] Beta 0.9.0: `fix/client-library-path` (#13), `fix/script-sections` (#14) and `feature/beta-0-9-settings` (#15 and three new settings: `EditorShowLineNumbers`, `EditorWordWrap`, `CheckForUpdatesAtStartup`); the installer and `latest.json` are published on the website, which lists 0.9.0 and 0.8.0 as downloads
- [x] Check for updates. Website builds verify the signature on `https://www.easystems.pro/latest.json` and the installer SHA-256 before running an accepted update. The real install-over-install path remains untested.

### Licensing

- **Model (decided 2026-12-07):** every installation gets a 14-day free trial from its first start, then needs a license. This replaces the earlier "free for non-commercial use" model in the app.
- **UI & abstraction:** `ILicenseService.Current` is the standing (`Trial` / `TrialEnded` with the trial's end, `Valid`, `Expired`); `ActivateAsync` answers a key (`Invalid`, `NetworkError`, `BackendUnavailable` leave the standing as it was), so the welcome UI stays independent of the future Software Solutions backend. No fake endpoints, fake key validation or hardcoded secrets.

- [X] Licensing integration (Welcome page + decoupled `ILicenseService`):
  - [x] UI & `ILicenseService` contract
  - [x] 14-day trial for everyone, shown (known-bugs #7, `fix/license-trial-reminder`): the trial starts the first time FireStudio opens (`license.json`); the welcome page shows the days left, or that the trial ended, and always asks for a key until one is active
  - [x] Licence keys: `ServerLicenseService` against the Software Solutions server (`feature/license-server-client`): one server-issued trial per machine (reinstalling does not restart it, first launch must be online), key activation, Ed25519-signed leases verified offline with BouncyCastle, 30-day offline limit, check-in at startup. It is used once `LicensePolicy.ServerUrl` and `PublicKey` are set; until then the local trial runs as before. Tested against leases signed by the server's own Python code
  - [x] Preferences › License: the standing and a key box, so a key can be entered early
  - [x] Set `LicensePolicy.ServerUrl` (`https://asstsmadrid.vercel.app`, which proxies `/api` to the production server) and `PublicKey` (from `keys public` on that server), `feature/license-gate-0-9-1`. Checked against an isolated server with its own key: the app reached it, started a trial and activated a key. Without them (a development build) the app still enforces nothing
  - [x] Enforcing the end of the trial (`feature/license-gate-0-9-1`, owner's decision of 2026-12-17: block everything): with the server-backed service, an ended trial, an expired license or no verified standing (`TrialEnded`, `Expired`, `Unverified`) shows a modal window that offers only the key box, "Check again" and Exit; it closes by itself once a trial or license is in force. Checked in the real app against an isolated server with a 0-day trial: locked at start, unlocked by a valid key, locked again while open when the server revoked the license, Exit ends the process. Limits: the standing is re-read at start and when a check-in changes it, not by the clock while FireStudio stays open (a trial that ends mid-session locks at the next start); a development build without a server never locks
  - [x] Fixed: the licensing server rejected every request from a real build (HTTP 422) because the app sent its version with the `+<commit>` build metadata (over the server's 40-character limit). Found only by running the app against a server


**Policy decisions requiring clarification before backend integration:**

1. *After the trial:* decided 2026-12-17: everything is blocked except entering a key (see Enforcing the end of the trial). The reinstall question is answered: the server keeps the trial per machine (a new Windows install or a VM still gets a new one).
2. *Offline & renewal grace:* decided with the server: a lease lasts 30 days, renewed at each start; an expired license shows `Expired`.
3. *Seat / activation binding:* decided: per machine (hash of `MachineGuid`), a seat frees itself after 60 days without a check-in; freeing one by hand is a server command (`license release`). Deactivation from the app is not built.
4. *Purchase & portal URLs:* final Software Solutions checkout/licensing URL once the website backend goes live (the welcome page points to the repository's GitHub issues for now).

---

## After 1.0

- [ ] Follow Windows high contrast settings (see [Accessibility](#accessibility)).

## Explicitly out of scope for now

- OLAP / cross-classified table tools (look into when we get into the more advanced stages and see how much effort this will take)
- Legacy InterBase-only quirks IBExpert still carries for backward compatibility but that don't apply to modern Firebird versions
- Reading system audit files configured privately on the server (`AuditTraceConfigFile`): Firebird has no remote way to fetch them, and the Trace Viewer starts its own user traces instead

## Appendix: Architecture readiness audit (2026-12-07)

A record of the audit; every gap it found that is still open is tracked in the lists above.

Audited `src/FireStudio.App/` (shell, `Theming/`, `Features/`, `Connections/`, `Commands/`), `docs/architecture.md`, and `docs/theme.md`. **Conclusion: the architecture is already well prepared and requires no structural modification.**

- **Three-layer & MVVM boundaries:** `FireStudio.Core` (C++20) → `FireStudio.Bridge` (C++/CLI) → `FireStudio.App` (WPF, CommunityToolkit.Mvvm, DI with `ValidateOnBuild`) are clean and respected. Async `IDatabaseSession` calls run on `Task.Run`; UI motion does not block database operations.
- **Dynamic theming & tokens:** `Palettes/Merlot.xaml` and `Palettes/Linen.xaml` share identical semantic keys via `DynamicResource`, enforced by `ThemeRulesTests` and `ControlGalleryTests`. Note for WPF motion: control template animations should target `Opacity` and `RenderTransform` (`TranslateTransform` / `ScaleTransform` / `RotateTransform`) rather than `SolidColorBrush.Color` so live palette swaps remain instant and conflict-free.
- **Shell, docking & performance:** `WindowChrome` (Windows 11 `HTMAXBUTTON` Snap Layouts, DPI-aware maximize padding) and AvalonDock (`DockTheme` + `Docking.xaml` islands) are solid. `DataGrid` and `QueryHistoryView` use UI virtualization with container recycling; keep virtualized row/cell templates free of per-row entrance animations or drop-shadow effects.
- **Verified gaps found during inspection (prioritized below; status in brackets):**
  1. *[Done]* *Needed / Bug:* Activity Bar in `MainWindow.xaml` lacks a `DataTrigger` for `ContentId="history"` (`QueryHistoryViewModel`), leaving the Query History button blank despite `Icon.Clock` already existing in `Icons.xaml`.
  2. *[Done]* *Needed:* `DialogService.Confirm` still calls `System.Windows.MessageBox.Show` (unstyled light OS chrome over Merlot) instead of the themed `ChoiceDialog`.
  3. *[Done]* *Needed:* `Theming/Motion.xaml` (`Motion.*`, `Easing.*`) is missing, and `Progress.xaml`'s indeterminate shimmer loops unconditionally instead of stopping when `SystemParameters.ClientAreaAnimation` is false (reduced motion).
  4. *[Done; the license panel became the 14-day trial reminder, known-bugs #7]* *Needed:* `WelcomeView` is still a minimal placeholder without saved connection cards, primary/secondary pill actions, keyboard shortcuts, hero glow, or commercial/non-commercial licensing path.
  5. *[Partly done: placeholders, micro-interactions, dialog entrance, status bar connection/transaction; tab icons, dirty dot and drop indicator shapes remain — Shell]* *Polish:* Input placeholder attached property (`Placeholder.Text`), subtle micro-interactions on toggle/expander/focus/tab indicators and dialog entrance, richer status bar (active connection / transaction state), document tab icons + dirty dot, and AvalonDock drop indicator shapes.
  6. *[Deferred; tracked in Shell, Screens and dialogs, Preferences and After 1.0. The `design-tokens.json` generator is done since (`feature/design-tokens`)]* *Deferred / Separate milestones:* Command palette (`Ctrl+K`), toast notifications, overlay dialog host (scrim over main window), connection colours, folded menu, Follow Windows / ligatures / zebra rows / compact density preferences, `design-tokens.json` generator.
  7. *[Done: large buttons with the app's 6 px corners, `fix/welcome-buttons`]* *Polish:* Buttons around Connect to a database in welcome page are malformed and should be square with rounded edges
