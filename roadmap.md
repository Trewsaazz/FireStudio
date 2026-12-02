# FirebirdStudio Roadmap

The long-term goal: match and eventually beat  what other clients can do, with a modern UI and none of the 2004-era baggage. This list is essentially what a firebird client should do, broken into phases so the project has a sane build order instead of trying to do everything at once.

Nothing here is set in stone — phases can reorder, and some items may get cut if they turn out to be dead weight nobody actually uses.

## Technical decisions

- **Architecture:** native C++ core → thin C++/CLI bridge → C# WPF application
- **Minimum Firebird version:** 3.0 (uses the OO API; 2.5 and older are not supported)

## Phase 0 — Foundation

### Project groundwork

- [x] Solution scaffolding — native C++ core, C++/CLI bridge, WPF app
- [x] Build setup and CI (build + tests on every push)
- [x] Logging and centralized error handling (core → bridge → UI)
- [x] Unit test projects for the core and the app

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
- [x] Blob viewer/editor (text, image, binary preview)
- [ ] Visual editors for creating/altering objects without hand-writing DDL: tables, fields, views, indices, domains, exceptions, generators
- [ ] Dependencies viewer — what references a given object, and what it depends on
- [ ] Database properties viewer (ODS version, character set, size, etc.)

## Design foundation

Groundwork for a modern look (in the spirit of Google's, Antigravity's and OpenAI's current design), done before the object editors so every new screen is built on it. See [docs/architecture.md](docs/architecture.md#theming).

- [x] Design tokens — palette, type scale and metrics in `Theming/`, used through `DynamicResource`
- [x] Every hard-coded colour, font and size in views and code replaced with tokens
- [x] Theme service — swaps the palette at runtime (light finished; dark palette drafted, not offered yet)
- [x] AvalonDock colours driven by the same palette (VS2013 templates for now)
- [x] Rule tests — fail on colour or font literals, unknown resource keys, or view styles that skip the theme's base style
- [ ] Design direction — moodboard and a mockup of the main window (palette, type, spacing, radii, icon style)
- [ ] Control templates — restyle every standard control (buttons, inputs, grid, tree, tabs, menus, scrollbars, tooltips) from the tokens
- [ ] Icon system — one open-licence vector icon set (e.g. Lucide or Material Symbols), used from a single resource
- [ ] Bundled UI font with an open licence (e.g. Inter or Geist), set in `Font.UI`

## Phase 2 — SQL & Development Tools

- [ ] SQL editor with syntax highlighting, multiple tabs and simple themes
- [ ] Query results grid with export
- [ ] Autocomplete / code completion for table, column, and procedure names
- [ ] Visual query builder (drag tables in, build joins visually)
- [ ] Script executive — run multi-statement DDL/DML scripts as a unit
- [ ] Stored procedure & trigger editor with syntax highlighting
- [ ] Stored procedure/trigger debugger — breakpoints, step-through, variable inspection
- [ ] Execution plan viewer/analyzer

## Phase 3 — Schema & Metadata Tools

- [ ] Extract metadata — generate a full DDL script for the database or a single object
- [ ] Search in metadata — find text across all database objects
- [ ] Copy object DDL to clipboard
- [ ] **Database comparer** — diff schema between two databases, generate a sync script
- [ ] Table data comparer — diff row-level data between two tables/databases
- [ ] HTML/PDF database documentation generator
- [ ] Database designer / ER diagram — visual schema modeling, reverse-engineer an existing DB into a diagram

## Phase 4 — Administration

- [ ] User manager (create/alter/drop database users)
- [ ] Grant/permissions manager — visual editor for object- and role-level grants
- [ ] Role editor
- [ ] Backup/restore — GUI wrapper around `gbak` with progress feedback
- [ ] Database validation & repair
- [ ] Database shutdown / bring online
- [ ] Secondary files manager (multi-file databases)
- [ ] Server properties/log viewer
- [ ] Firebird instance manager — handle multiple installed Firebird versions/services

## Phase 5 — Monitoring & Performance

- [ ] Active transaction monitor
- [ ] SQL monitor — see live queries hitting the database in real time
- [ ] Database statistics (page usage, fragmentation, record versions)
- [ ] Index selectivity recompute
- [ ] Index usage/analysis
- [ ] Stored procedure/trigger/view analyzer — flag unused or problematic code
- [ ] Trace/audit log viewer (via Firebird's trace API)

## Phase 6 — Import / Export / Reporting

- [ ] CSV export (per table or per query result)
- [ ] CSV/ODBC data import
- [ ] Report builder / custom report designer
- [ ] Test data generator — populate tables with realistic dummy data

## Phase 7 — Quality of Life

- [ ] Customizable keyboard shortcuts
- [ ] Customizable panel layout (save/restore docking layouts)
- [ ] To-do list panel for tracking database-related tasks
- [ ] UI localization support
- [ ] Code snippets/templates for SQL & PSQL
- [ ] Command-line companion tool — headless script execution (IBExpert's `IBEScript.exe` equivalent)

### Visual design & polish

The default AvalonDock look is functional but dated — this is the pass to make Brezee feel like a modern app instead of a 2004-era tool clone.

- [ ] Visual redesign pass — modern theme (spacing, iconography, color palette), applied consistently across panels, dialogs, and the welcome page
- [ ] Light/dark theme support with a consistent, polished look in both, and a setting to choose
- [ ] Custom docking look and title bar, replacing the VS2013 docking theme and the standard window frame
- [ ] Micro-animations and transitions — panel docking, tab switches, loading/progress states, dialog open/close

## Website

Separate from the app's phases; it will be built later.

- [ ] Project website
- [ ] Commercial license page — where companies can buy a license (linked from `LICENSE` and the README)
- [ ] Downloads page

## Explicitly out of scope for now

- OLAP / cross-classified table tools
- Legacy InterBase-only quirks IBExpert still carries for backward compatibility but that don't apply to modern Firebird versions

---