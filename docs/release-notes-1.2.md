# FireStudio 1.2 release notes

## SQL and PSQL editing

- **Multi-cursor editing.** Edit several places at once in SQL, procedures and triggers. Use **Ctrl+Alt+click** to add or remove a cursor, **Ctrl+Alt+Up/Down** to add one on a neighboring line, **Ctrl+Shift+M** to select the next matching occurrence, or **Ctrl+Shift+L** to select all matches. Type, paste, delete, indent or comment at all the cursors, and undo each edit in one step. Press **Esc** to return to a single cursor. **Alt+drag** selects a rectangular block of text.
- **Visible whitespace and file format.** Enable **Preferences → Editor → Show whitespace** to see spaces, tabs and line endings in code editors. The SQL tab status bar identifies the file encoding, whether it has a byte order mark, and its line endings, including mixed formats.
- **Go to line and bookmarks.** Press **Ctrl+G** to jump to a line, **Ctrl+F2** to bookmark the current line, **F2** to visit the next bookmark, or **Shift+F2** to go back. Bookmarks follow text edits and return with restored SQL tabs.
- **Line editing tools.** Right-click an editable SQL or PSQL editor and open **Line Tools** to duplicate, move, join or sort lines, or convert selected text to upper or lower case. Use **Shift+Alt+Down** to duplicate lines, **Alt+Up/Down** to move them, and **Ctrl+J** to join them.
- **Programming font ligatures.** Enable **Preferences → Editor → Font ligatures** with a supporting code font to display combined operator glyphs such as `>=` and `!=`. The underlying SQL text is preserved.
- **Per-query execution I/O stats & Firebird 5 `RDB$PROFILER`.** Every SQL Editor run now captures page fetches, disk reads/writes, marks, memory delta, and per-table indexed vs. natural reads in an **Execution Stats** output tab. On Firebird 5, use **Profile** (`sql.profile`) to capture line-by-line PSQL timing via `RDB$PROFILER`.
- **Live session control in Monitoring.** **Active Transactions** and **SQL Monitor** now highlight the Oldest Active Transaction (OAT) and let DBAs cancel running statements (`MON$STATEMENTS`) or terminate hung attachments (`MON$ATTACHMENTS`) with confirmation.
- **True Read-Only connections, folders, and export/import.** Connections can now be marked **Read-Only** (enforcing `isc_tpb_read` in the C++ Core and locking grid/object edits in the UI), organized into collapsible Explorer folders (e.g. `Prod`, `Staging`, `Dev`), and exported/imported as password-free JSON bundles via the Command Palette (`connections.export`, `connections.import`).
- **Pin Results tabs & compare result sets.** Pin any SQL Editor results tab (`Pin / Unpin`) to keep it open across subsequent runs, then click **Compare…** to diff two result sets row-by-row and cell-by-cell alongside their execution time and I/O stats deltas.
- **Visual editors for PSQL Functions & Packages.** `ObjectEditor` now supports `CREATE OR ALTER FUNCTION` (inputs, return type, `NOT NULL`, `DETERMINISTIC`, SQL security, PSQL body) and `CREATE OR ALTER PACKAGE` (header, body, and properties).
- **`nbackup` incremental backup & lock/unlock.** **Database Maintenance** now includes an **Incremental (nbackup)** tab for level 0/1/2 backups, multi-file chain restores, snapshot lock/unlock (`-L` / `-N`), and snapshot fixup (`-F`).
- **Data Pump & richer data formats.** Transfer tables or query results directly between two open Firebird connections (`tools.dataPump`, supporting batched `INSERT` and `UPDATE OR INSERT`), and export/import JSON, Excel `.xlsx`, and SQL `INSERT` scripts from Table Data and SQL Editor results.
- **Data Grid power pack.** Table Data now includes a toggleable inline **Value Inspector** (pretty-printed JSON, XML, and binary hex preview, also configurable in Preferences and the Setup Wizard), **Duplicate Row**, **Paste TSV** from spreadsheets as staged rows, and **Undo / Redo** of staged edits.
- **Local object version history & SQL tab diff.** Applying changes to procedures, functions, packages, triggers, or views automatically snapshots the DDL locally (configurable in Preferences and the Setup Wizard) with a **History…** diff & restore viewer, and **Query → Compare Open SQL Tabs…** diffs any two open SQL tabs side by side.
- **Saved & shared queries library.** Open **View → Saved Queries** (`Ctrl+Alt+Q`) or search from the Command Palette (`Ctrl+K`) to manage reusable SQL cards with inline-editable titles, descriptions, tags, folders, and `:param` hints. Includes a dedicated **Starter Pack** of Firebird 3–5 diagnostic queries, folder-backed `.sql` team sharing with live reload, `.json`/`.zip` bundle import/export, local revision history, and concurrent **Multi-DB** read-only execution.

## Startup and recovery

- **Safe-mode startup.** Run `FireStudio.exe --safe-mode` to open a fresh workspace if a previously restored tab prevents startup. Your previous workspace is protected for the next normal launch. Save any new SQL to a file before exiting safe mode.
- **More comfortable welcome text.** The multilingual first-launch messages use improved paragraph spacing.
- **Pin important tabs.** Right-click a document tab and choose **Pin Tab** to move it to the left of its pane. Pinned tabs stay open when you use **Close Others** or **Close to the Right**. SQL and query-builder pins return with your saved session.
- **Alternating row colors.** Enable **Preferences → Appearance → Alternating row colors** to make every other grid row easier to distinguish. Selection and staged changes retain their own colors.
- **Follow Windows theme.** Enable **Preferences → Appearance → Follow Windows theme** to switch automatically between Forge in dark mode and Ignition in light mode as Windows changes. Turning it off restores your previous built-in or custom theme.
- **First-launch setup wizard.** First launch opens a 5-step setup wizard covering language, theme & density, editor font/ligatures & zebra rows, keymap preset, and startup behavior, with live previews, **Use default** per step, and **Skip setup**. Re-open it anytime via **Setup Wizard…** in the Command Palette (`Ctrl+K`).
- **Polished floating windows.** Detached SQL editors, data grids, and tool windows now share FireStudio's 36 px title bar, flame mark, Windows-style caption buttons, and island canvas framing across monitors.
- **No startup license gate flash.** During the active 14-day trial or when a valid license is already present, FireStudio resolves license standing before showing any license prompt.

## Database objects

- **Copy DDL before dropping.** Choose **Copy DDL and Drop** in an object's drop confirmation to retain its current definition in the clipboard. The drop only proceeds after a successful copy. Back up table rows separately if needed.
