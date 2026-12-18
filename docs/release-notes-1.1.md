# FireStudio 1.1 release notes

## Data and monitoring

- **Save table data to CSV.** Use **Export CSV** in a table or view to save all committed rows that match the applied filter, in the current sort order.
- **Save SQL results to CSV.** Use **Export shown rows** in a results tab to save the rows in its current filter and sort order. Select **Load all** first if you need the rest of the result.
- **Import CSV into a table.** Open the destination table and choose **Import CSV**. The first record names the destination columns. FireStudio appends the rows and rolls back the import if a record fails.
- **Follow foreign keys in Table Data.** Right-click a foreign-key cell (or press **F12**) to jump to the referenced parent row, or use **Referencing rows** on any row to open child tables filtered to rows referencing it.
- **Find, filter by value, and selection aggregates in Table Data.** Press **Ctrl+F** to search loaded rows, right-click any cell to **Filter by this value**, and select multiple cells to see live **Count**, **Sum**, **Avg**, **Min**, and **Max** in the status bar.
- **SQL safety checks and named parameters.** FireStudio warns before running `UPDATE` or `DELETE` without `WHERE` (configurable in Preferences) and confirms `DROP` on production connections. Statements with `:name` parameters prompt for values and remember your last entries.
- **Explorer filter, SQL templates, and editor hover info.** Filter objects in the Database Explorer, right-click any table, view, or procedure to generate `SELECT`, `INSERT`, `UPDATE`, `DELETE`, or `EXECUTE PROCEDURE` templates, and hover over object names in SQL/PSQL editors to inspect columns and signatures.
- **Connection colours, drag-and-drop files, and tab close actions.** Tag saved connections with a colour in the Connect dialog or Explorer menu, drag `.fdb` or `.sql` files onto the FireStudio window to open them, and use **Close Others** or **Close to the Right** from document tab menus.
- **Go to Definition and Find Usages in SQL and PSQL editors.** Press **F12** or **Ctrl+Click** on a table, view, procedure, function, or package name (or package routine) to open its editor or source viewer, and press **Shift+F12** (or use **Find Usages** in the context menu) to inspect its dependencies.
- **See short queries in SQL Monitor.** Open **Tools → SQL Monitor → Live events** and start a trace. The feed can show statements that finish between snapshots, with plans, timings, errors, and a filter. Local Firebird 3 databases opened with the bundled ODS 12.0 engine are still limited to snapshots.
- **Trace databases with hyphens in their filenames.** Trace no longer rejects the database filter for these names. Remote traces and their permission checks were verified on Firebird 3 and 5.
- **Use trace evidence in Code Analyzer.** On refresh, successful trace events remove the “no known callers” finding for the standalone procedures and functions they identify. Inactive and invalid code still appears in the analyzer.
- **SQL editor formatting fix.** Format and delete SQL even when the editor has marked errors. Error markers on affected statements are safely hidden until the next check.
- **Legacy UDF declarations.** Opening a legacy external function shows its database declaration, entry point and library in the read-only function viewer.

## Startup and preferences

- **Command palette and quick open.** Press **Ctrl+K** (or **Ctrl+Shift+P**, or click the title-bar search pill) to fuzzy-search commands, database objects, saved connections, and recent databases. Press **Ctrl+P** to jump straight to tables, views, procedures, functions, packages, triggers, and other objects across connected databases.
- **English and Spanish.** Select your language in **Preferences → Appearance**. Restart FireStudio to refresh text in windows that are already open.
- **Choose what opens at startup.** Show the launcher, restore your last session, open the Welcome page, or reconnect to selected saved databases.
- **Customize shortcuts.** Use the FireStudio, IBExpert-style, or VS Code-style keymap. Assign, clear, or reset individual shortcuts in Preferences, and review conflicts before replacing a shortcut.
- **Make your own theme.** Open **Preferences → Appearance → Make your own theme** to preview dark or light starting colors and edit the window, panel, border, text, and accent colors. Apply the result once it passes the contrast checks, or switch back to your built-in theme.
- **First-run welcome.** New users see a welcome note with contact and feedback information.
- **Portable mode.** In a writable app folder, create an empty file named `FireStudio.portable` beside `FireStudio.exe` before launch. The app writes settings, connections, sessions and logs to `FireStudioData` beside the executable. Saved passwords and license leases keep their Windows user and machine bindings.

## Installation and licensing

- **Microsoft Store packaging.** The Store package includes the .NET desktop runtime and receives its updates through the Store. Its taskbar assets support the FireStudio flame without the Windows accent-color background.
- **Updated FireStudio logo.** The new filled flame appears in the desktop app, Windows icon, installer, Store artwork and EASystems software catalog. Microsoft Store listing art includes both poster and box art sizes and the two square display icons.
- **Theme-aware flame.** The logo inside FireStudio uses the active theme's flame gradient, matching the launcher wordmark and trial banner.
- **Microsoft Store taskbar icon fix.** The MSIX now includes the resource index Windows needs to select the transparent flame without an accent-color background. Verified locally with a separate installed test package.
- **License requests and purchases.** Visit [easystems.pro](https://easystems.pro) to request a free non-commercial license or buy a commercial license.

[Full history of changes on the Release 1.1 branch](https://github.com/Trewsaazz/FireStudio/compare/46c060a23253eb850d7ae8683f7e76a7df0046b7...release/firestudio1.1)
