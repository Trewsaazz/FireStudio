# Screen snapshots

Snapshots render real FireStudio screens, over fake data, to PNG files, so a person or an AI agent
can look at a screen without starting the app and clicking to it. Every UI change should end with
rendering the screens it touches and looking at them.

## Running them

Build first (`eng\build.cmd`), then:

```powershell
./eng/snapshots.ps1                                  # every screen, Merlot and Linen
./eng/snapshots.ps1 -Themes all                      # every theme
./eng/snapshots.ps1 -Themes Merlot,Obsidian -Screen TableDataCompare
```

The images go to `artifacts/snapshots/<Theme>/<screen>.png` at the repository root (gitignored),
at 2x scale. `FIRESTUDIO_SNAPSHOTS_DIR` puts them elsewhere. The snapshots are ordinary tests with the
trait `Category=Snapshots`, so they also run with the rest of the app tests and fail on binding errors.

## How it works

- `tests/FireStudio.App.Tests/Snapshots/Snapshot.cs`: `Snapshot.Render(view, theme, name)` hosts the view
  on a panel-coloured island of the document size (1280 x 800 unless given), applies the theme, lets
  deferred layout run and writes the PNG with `RenderTargetBitmap`. `Snapshot.Themes()` reads
  `FIRESTUDIO_SNAPSHOT_THEMES` (default Merlot and Linen).
- `tests/FireStudio.App.Tests/Snapshots/ScreenSnapshots.cs`: one test per screen and state. Each builds
  the real view model over `FakeSession` data, as the feature's own view tests do, and renders it.
  Motion is turned off (`MotionSettings.OverrideForTest(false)`), so each image shows the settled state.

## Screens

| Test | Image | State |
| ---- | ----- | ----- |
| `TableDataCompare_BeforeCompare` | `table-data-compare-before.png` *(D3.2 reference)* | Two tables picked, nothing compared yet |
| `TableDataCompare_Running` | `table-data-compare-running.png` *(D3.2 reference)* | Comparison running with activity line and Cancel button |
| `TableDataCompare_Results` | `table-data-compare-results.png` *(D3.2 reference)* | Changed, left-only and right-only rows, first one selected |
| `WelcomePage` | `welcome.png` | Two saved connections, one marked production |
| `SqlEditor` | `sql-editor.png` | Statement selected with result grid populated |
| `TableData` | `table-data.png` | Staged modified, deleted and added rows, NULLs and BLOB chip |
| `Explorer` | `explorer.png` | Connected database expanded to its tables |
| `ObjectEditor_Table` | `object-editor-table.png` | Table editor with constraints, selected column details and DDL preview |
| `SchemaCompare` | `schema-compare.png` | Added, modified and removed objects with first difference selected |
| `QueryBuilder` | `query-builder.png` | Two joined tables with aggregate, alias, criterion and sort |
| `PreferencesDialog` | `preferences-dialog.png` | Preferences dialog content on the Appearance page |
| `ConnectDialog` | `connect-dialog.png` | Connect dialog content with server connection fields |
| `Dependencies` | `dependencies.png` | Uses and Used by entries for a table |
| `DatabaseProperties` | `database-properties.png` | Database properties document with description and secondary file |
| `DesignerRendersRelationshipsAndInspector` | `database-designer.png` | ER diagram with an isolated table, a composite foreign key and a self-reference |
| `ThemedGridResolvesBindingsWithRowsAndRefreshError` | `active-transactions.png` | Transaction monitor with a retained snapshot after a refresh error |
| `ThemedViewResolvesBindingsWithAStatementSelected` | `sql-monitor.png` | SQL monitor with a running and a stalled statement and the selected statement's text |
| `ThemedViewResolvesBindings` (statistics) | `database-statistics.png` | Database statistics with counters and a failed physical report |
| `ThemedViewResolvesBindings` (indexes) | `index-statistics.png` | Index statistics with a selected index and a statement to check |
| `ThemedViewResolvesBindings` (analyzer) | `code-analyzer.png` | Code analyzer with inactive, invalid and unreferenced findings |
| `ThemedViewResolvesBindings` (trace) | `trace-viewer.png` | Trace viewer with a statement finish event selected and an error event |
| `SecurityDocumentRendersGrantAndAccessViews` | `database-security.png`, `database-security-diagram.png` | Direct, role and PUBLIC grants, with the paths shown in a separate diagram |
| `MaintenanceViewRendersInForge` | `database-maintenance.png` | Backup and restore setup with an operation output panel |

## Adding a screen

1. Find the feature's view test in `tests/FireStudio.App.Tests/Features/`: it already shows how to build
   the view model over fake data.
2. Add a test to `ScreenSnapshots.cs` in the same shape as the others: realistic data (names and values
   a real database would hold, not "A" and "B"), the state worth looking at (results, a selection, an
   error), then `Snapshot.Render` with a kebab-case name.
3. Add it to the table above.

## Limits

- Only what is inside the view is drawn: not the window's title bar, open menus or dropdowns (separate
  popup windows) or AvalonDock's floating panels. `ControlGalleryTests` shows popups by laying their
  content out on its own.
- A view whose XAML resolves a theme style with `StaticResource` when it is built gets the style before the
  theme is in reach; `TableDataRenderTests` shows how to rebase such a style.
