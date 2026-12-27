# Known bugs

Runtime bugs discovered while testing the app. **Every entry here must be fixed and ticked before continuing with new features or milestone 2 (`feature/script-engine`).**

See the logs in `BugLogs/` (captured from `%LOCALAPPDATA%\FireStudio\logs`, ignored by `.gitignore`) for the full stack traces and error output.

---

## 1. [x] New SQL Editor and Query Builder fail with `TargetInvocationException` / `NullReferenceException` in `SearchPanel`

- **Severity:** Fatal for SQL editing and Query Builder (prevents opening a new SQL Editor or Query Builder tab and triggers repeated unhandled-error dialogs on layout passes).
- **Observed when:** Opening a new SQL Editor or Query Builder after connecting to a Firebird 3.0 database (`WI-V3.0.14.33856 Firebird 3.0`).
- **Symptom:** A cascade of error windows reading *"Exception has been thrown by the target of an invocation."*
- **Log details (`BugLogs/firestudio-20261207.log`, lines 8–100, 1457–1681, 3079–4591, 4970+):**
  - `System.Reflection.TargetInvocationException` → `System.NullReferenceException` at `ICSharpCode.AvalonEdit.Search.SearchPanel.MarkerCornerRadiusChangedCallback(DependencyObject d, DependencyPropertyChangedEventArgs e)`
  - Triggered from `SqlTextEditor..ctor()` (`src/FireStudio.App/Features/SqlEditor/SqlTextEditor.cs:47`, `SearchPanel.Install(this)`) during `SqlEditorView.InitializeComponent()` and `QueryBuilderView.InitializeComponent()`, and re-thrown on subsequent `ContextLayoutManager.UpdateLayout()` passes.
- **Where:** `src/FireStudio.App/Theming/Controls/SqlEditor.xaml:66-68` (`<Style TargetType="search:SearchPanel">` sets `<Setter Property="MarkerCornerRadius" Value="2" />`) and `src/FireStudio.App/Features/SqlEditor/SqlTextEditor.cs:47`.
- **Root cause:** Applying `MarkerCornerRadius` via the implicit `SearchPanel` style invokes `SearchPanel.MarkerCornerRadiusChangedCallback` while `SearchPanel` is attaching to the visual tree before its internal text-marker renderer is initialized.
- **Fixed in `fix/editor-search-panel-and-recent-menu`:** the style no longer sets `MarkerCornerRadius`; `SqlTextEditor` sets it after `SearchPanel.Install`, next to the marker brush. Tests: `SqlEditorViewTests.SearchPanel_AppliesThemeAndCornerRadiusWithoutErrors` (SQL editor and query builder, both themes) and `ThemeRulesTests.SearchPanelStyle_DoesNotSetMarkerCornerRadius`.

## 2. [x] Recent Connections menu and connection recording throw `"Specified element is already the logical child of another element"`

- **Severity:** Breaks opening recent connections from the File menu and causes unhandled-error dialogs when hovering/clicking menus or opening a connection.
- **Observed when:** Navigating the `File` / `Recent Connections` menu and when connecting to a database (which updates `RecentConnections`).
- **Symptom:** Repeated error windows when clicking through menus; opening recent connections from the menu does not work.
- **Log details (`BugLogs/firestudio-20261207.log`, lines 4596–4959):**
  - `System.InvalidOperationException: Specified element is already the logical child of another element. Disconnect it first.` (followed by `System.NullReferenceException` in `System.Windows.Controls.Primitives.Popup.OnWindowResize`)
  - Occurs in `MenuItem.OpenMenu()` / `ItemsControl.PrepareItemContainer` when opening the submenu, and in `RecentConnections.Record()` (`src/FireStudio.App/Connections/RecentConnections.cs:113`) when adding a connection to `Recent.Items`.
- **Where:** `src/FireStudio.App/MainWindow.xaml:72-86` (`Menu_RecentConnections` `MenuItem.ItemContainerStyle`).
- **Root cause:** `MenuItem.ItemContainerStyle` sets `Header` directly to a single `<TextBlock>` instance (`<Setter Property="Header"><Setter.Value><TextBlock>...</TextBlock></Setter.Value></Setter>`) instead of using `HeaderTemplate` (`DataTemplate`), so WPF attempts to parent the same `TextBlock` under multiple `MenuItem` containers.
- **Fixed in `fix/editor-search-panel-and-recent-menu`:** the menu draws each entry with an `ItemTemplate` (a new `TextBlock` per item); the container style keeps the tooltip and command. Test: `MainWindowTests.RecentConnectionsMenu_HandlesMultipleAndUpdatedEntriesWithoutLogicalChildErrors` (several entries, one re-recorded, submenu opened).

## 3. [x] Local Firebird 3.0 database (`ODS 12.0`) fails to connect with `"unsupported on-disk structure ... found 12.0, support 13.1"`

- **Severity:** Blocked opening local Firebird 3.0 (`ODS 12.0`) `.fdb` files.
- **Observed when:** Connecting locally to `PERSONAL_DEVEL.FDB` on 2026-12-02.
- **Log details (`BugLogs/firestudio-20261202.log`, lines 15–16):**
  - `[ERR] Core.Firebird: Could not connect to C:\Users\trews\Desktop\AFEX\Phi\dbs\PERSONAL_DEVEL.FDB: unsupported on-disk structure for file C:\USERS\TREWS\DESKTOP\AFEX\PHI\DBS\PERSONAL_DEVEL.FDB; found 12.0, support 13.1`
- **Resolution:** Already fixed in `fix/ods12-engine12` (`src/FireStudio.Core/src/connection.cpp:44-45`, `"Providers=Engine13,Engine12"`, bundled `Engine12`; tracked in `roadmap.md`). Verified working for `PERSONAL_DEVEL.FDB` in `BugLogs/firestudio-20261207.log` (line 7).

## 4. [x] `Core.Firebird: Statement failed: validation error for variable ID_OBRA, value "*** null ***"`

- **Severity:** Statement execution error (not an unhandled app crash; FireStudio handled the error and exited cleanly with code 0).
- **Observed when:** Connected to `PERSONAL_TEST.FDB` (`WI-V3.0.14.33856 Firebird 3.0`) on 2026-12-03.
- **Log details (`BugLogs/firestudio-20261203.log`, lines 8–13):**
  - `[ERR] Core.Firebird: Statement failed: validation error for variable ID_OBRA, value "*** null ***"`
  - `-At function 'OBRA_VALIDA'` / `At trigger 'ALBARA_TERCER' line: 5, col: 3` (logged twice, at `17:02:38.325` and `17:02:57.365`).
- **Not a bug (owner, 2026-12-07):** the error comes from the database's own trigger (`ALBARA_TERCER`, through `OBRA_VALIDA`) refusing a NULL `ID_OBRA`. FireStudio showed Firebird's message and rolled the statement back, as it should; the grid only sends the columns that were filled in, so a row saved without that value fails the same way in any client. No change.
- **Notes:** Logged by `run_statement` (`src/FireStudio.Core/src/firebird/statement.cpp:715,730`). Because the log does not record the SQL text or caller, confirm whether this was a normal database trigger validation failure from a user-executed query / table edit (where `ID_OBRA` was `NULL`) or an issue in app-generated DML (such as `TableEdit`).

## 5. [x] Results Island in SQL Editor doesnt appear properly.

Theres no borders, its resizable but you cant see a ending or beginning, mistake.

- **Root cause:** the editor and the results shared one tone (`Surface.Panel`, the grid transparent), and the `GridSplitter` between them was invisible until hovered, so the results had no visible start, end or grip. The object editor's DDL preview and the query builder's lower tabs had the same problem. The results row was also a fixed height, so in a short window the bottom of the results ran past the document.
- **Fixed in `fix/sql-results-pane`:** the results sit in a framed card (`Border.Pane`: `Surface.Panel`, 1 px `Border.Subtle`, `Radius.Panel`, 12 px from the edges, contents clipped to the rounded corners by `RoundedClip`) below a splitter with an always-visible handle (`GridSplitter.Pane`). Before the first run the card shows an empty state ("No results yet" with a Run button). The editor and results rows are proportional (3\* and 2\*, each with a minimum), so the card stays inside a short window. The DDL preview and the query builder's lower tabs and splitters got the same treatment. Tests: `SqlEditorViewTests.Results_SitInAFramedPane_BelowAVisibleGrip`, the pane assertions in `ObjectEditorRenderTests` and `QueryBuilderViewTests`, `RoundedClipTests`, `ThemeRulesTests.GridSplitters_InViews_UseThePaneStyle`.

## 6. [x] FireStudioLogo.png 2 parent folders up is Not showing anywhere as the app icon, not in taskbar, not in taskmanager

- **Root cause:** the app had no icon: no `ApplicationIcon` in the project and no `Icon` on the windows, so Windows showed its generic one.
- **Fixed in `fix/app-icon`:** the logo is in `src/FireStudio.App/Assets/`; `eng/generate-app-icon.ps1` turns it into `FireStudio.ico` (16 to 256 px, the black background made transparent, the outline thickened at small sizes). The exe carries it (`ApplicationIcon`), so Explorer, the taskbar and Task Manager show it, and `Window.Base` sets it on every window. Tests: `AppIconTests`.

## 7. [x] The app asks for a license only if commercial but it should always ask for a license and remind the user that their trial expires in X days, the trial is 14 days from the moment the app is opened for the first time. We have no way yet of validating or generating licenses so this should be added to the roadmap close to the release of version 1.0, but corrected visually now, until then leave abandoned til then

- **Fixed visually in `fix/license-trial-reminder`:** every installation now gets a 14-day free trial from its first start (kept in `%APPDATA%\FireStudio\license.json`). The welcome page always shows the days left ("Free trial · 9 days left", "last day", or "Free trial ended" with the date) and the license key panel until a key is active; the non-commercial mode is gone from the app. Tests: `LocalLicenseServiceTests`, the licensing tests in `WelcomeViewModelTests`, `WelcomeViewTests.LicensePanel_ShowsUntilAKeyIsActive`.
- **Left for 1.0, as asked:** generating and validating keys and enforcing the trial's end (roadmap, Release). `README.md` and `LICENSE` still describe the PolyForm Noncommercial model; they need the owner's update before release.

## 8. [x] Preferences -> Editor is not scrollable, cannot edit settings

- **Root cause:** the dialog was a fixed 600 × 380 window that could not be resized, and its pages were plain stack panels. After the margins, the title bar and the Close row about 270 px were left for a page that needs about 350 px, so keyword case and part of "Suggest completions" were clipped with no way to reach them.
- **Fixed in `fix/preferences-editor-scroll`:** the pages sit in a `ScrollViewer` (vertical scrollbar only when needed, hints still wrapping), the dialog is 480 px high by default, resizable down to 520 × 340, and a page opens at its top. Tests: `PreferencesDialogTests` (every Editor setting can be reached and changed, both pages fit at the default size, the smallest window scrolls).

## 9. [x] All window title bars ignore the active dark theme

Description:

The Preferences window's title bar (Windows window chrome) is rendered with a white/light grey background, even when the Merlot (dark) theme is enabled.

This creates a noticeable visual inconsistency: the entire window uses the dark theme except for the title bar, which remains bright white and looks disconnected from the rest of the application.

Expected behaviour:

The title bar should respect the currently active application theme, using matching dark colours in dark mode and appropriate light colours in light mode.

The window chrome, title text, window controls and surrounding UI should feel visually integrated with the rest of FireStudio.

Actual behaviour:

The title bar retains the default light Windows appearance regardless of the selected application theme.

Priority: Visual polish / UI consistency.

- **Root cause:** the dialogs (Preferences, Connect, the blob editor, the choice and confirmation dialogs) used Windows' standard title bar, which Windows draws light whatever the app's theme. Only the main window drew its own.
- **Fixed in `fix/dialog-title-bars`:** `Window.Dialog` now draws the title bar from the palette (36 px, the title and a close button, a 1 px frame), and `WindowChrome` removes Windows' bar, so it is dark in Merlot and light in Linen, on Windows 10 and 11, and follows a theme change while the dialog is open. Dialogs that size to their content had an extra empty strip below them (WPF measures them with the standard bar first); `DialogChrome` measures them again. A rule test makes every new window use the style. Tests: `DialogChromeTests`, `ThemeRulesTests.Windows_ExceptTheMainOne_UseTheDialogStyle`.

## 10. [x] Database connection text at the top has malformed highlighting around it similar to the old "connect to database" malformed buttons, highlighting should be square with round borders

- **Root cause:** `Border.Chip` used `Radius.Pill` (999). WPF scales a corner radius larger than the element down to an ellipse's arc (half the width by half the height), so a wide, short chip came out as a lens, not a pill. The welcome buttons had the same problem (`fix/welcome-buttons`).
- **Fixed in `fix/no-pills`:** `Border.Chip` has the app's 6 px control corners (`Radius.Control`) and snaps to device pixels, which fixes every chip at once: the title bar's connection chip, the SQL editor's Production and Transaction chips, and the welcome page's Local and Production badges. The Preferences toggle's track is a rounded rectangle too, with a rounded-square knob; the theme tile's tick badge is an 18 px circle with a literal radius. `Radius.Pill` stays a token for the website but nothing in the app uses it. Tests: `MainWindowTests.ActiveConnectionChip_IsARoundedRectangle_NotAPill`, `ThemeRulesTests.Xaml_UsesNoPillRadius`.

## 11. [x] Some light themes are so similar in color islands are invisible, plus the menu is scrollable through the bar but not with the scrollwheel of the mouse

**Part 1, the light themes: fixed in `fix/light-theme-islands`.**

- **Root cause:** the collection's light themes list a Background (the lightest tone) and a Surface (a step darker); FireStudio's `canvas` seed is the darker one and `panel` (the islands) the lighter. The four themes were entered the other way round, and then the corrections "brightened the panel" up to the canvas. Measured in OKLab lightness, the islands were 0.015 *darker* than the canvas in Porcelain, 0.008 darker in Rosewater and identical in Sandstone (every other theme is 0.030 to 0.046 lighter, Linen 0.038). Sage's panel was `#FFFFFF`, the same as inputs and menus, so those had no tone against it, and Porcelain's hover and separators were the faintest of any theme. Nothing caught it: the contrast rules only measure text and marks.
- **Fixed:** Porcelain, Sandstone, Sage and Rosewater take the collection's darker tone as the canvas and a near-white of the same hue as the islands (a step of 0.037 to 0.045), the same shape as Linen; Porcelain's border is a little deeper. New tone separation rules in `ContrastRules` hold every palette to a visible step for the islands, hover, separators, inputs and menus (docs/theme.md, section 4); they flag exactly these four themes before the change and none after. Tests: `PaletteContrastTests` (every palette, and one case per rule that proves it catches its failure), `DesignTokensTests`.

**Part 2, the wheel: fixed in `fix/preferences-wheel-scroll`.**

- **Root cause:** Preferences > Appearance has 17 theme tiles, so its page scrolls (`PageScroller`). The tile list kept the base ListBox template, whose `ScrollViewer` (bars disabled, `CanContentScroll` off) marks every mouse wheel event over it as handled. The page around it only scrolled with its scrollbar.
- **Fixed:** `ListBox.ThemeTiles` has its own template, a `Border` around the `ItemsPresenter` with no ScrollViewer, so the wheel reaches the page. I checked the same trap elsewhere: the multi-line text boxes of the object editor forms and the other lists inside page scrollers let the wheel through when they have nothing to scroll (`WheelPassThroughTests` keeps it so); the tile list was the only one. Tests: `PreferencesDialogTests.MouseWheel_OverTheThemeTiles_ScrollsThePage` (over a tile, its swatch and the list, down and back up) and `ThemeTiles_HaveNoScrollViewerOfTheirOwn`, both failing against the old template.

## 12. [x] Context Variable title in the debugger is black in every theme, not legible, breaks visual style

The expander header now uses `Brush.Text.Primary` from the active palette. The
`DebuggerViewTests.Panel_RendersWithoutBindingErrors` test checks the rendered
header foreground in every shipped theme.

## 13. [x] In the beta 0.8.0 release build offered in the asstsmadrid.vercel.app webpage has a problem on startup, after installation, the app opens fine but when connecting to a database says database unavailable until you restart the app, after that, it opens databases fine.

- **Root cause:** the Firebird client was loaded by its bare name (`fbclient.dll`), which leaves the choice to Windows' DLL search order. That order starts with the folder of the *running program*; when FireStudio is not started from its own folder (the first launch after an install, or any launch that goes through `dotnet FireStudio.dll`), it falls through to System32 and takes any `fbclient.dll` the PC already has. A Firebird 3.0 one there was loaded in place of the bundled 5.0 client, and its first connect failed with "unavailable database" (the log of that run says "Firebird client 3.0 loaded", every later run says 5.0). Reproduced by starting the 0.8.0 build with `dotnet FireStudio.dll` on a PC with a Firebird 3.0 `fbclient.dll` in System32.
- **Fixed in `fix/client-library-path`:** `resolve_client_library` turns a bare name into the full path of the file next to the application's own DLL, so the bundled client always wins, and the log line now shows the path it was loaded from. Tests: `runtime_tests.cpp` in Core.Tests; the same launch that loaded the 3.0 client now logs "Firebird client 5.0 loaded from ...\\fbclient.dll".

## 14. [x] Not really a bug but the generated script when using the database comparer should divide the code using pretty comments, like divide user creaton, function altering, permissions, etc etc

- **Fixed in `fix/script-sections`:** the script the database comparer generates is now divided into titled sections, each introduced by a banner comment (`-- ====` / `-- Create tables` / `-- ====`) that appears only when the section has statements: drop triggers, views, indices, foreign keys and constraints; roles, exceptions, sequences and domains; create tables; alter tables (columns, keys and checks); package headers; routine stubs; views; functions; procedures; package bodies; triggers; drop packages and routines; drop and reorder columns; drop tables, domains, sequences, exceptions and roles; foreign keys; indices; descriptions. The comparer does not compare users or grants (only roles), so there are no sections for them; they would get their own if the comparer ever covers them. Tests: `SyncScriptGeneratorTests.Generate_DividesTheScriptIntoTitledSections_OnlyForPartsThatHaveStatements` and `Generate_LeavesOutTheDropSectionsWhenDropsAreOff`.

## 15. [x] Found while adding the 0.9 settings: Density, the launcher and reopen choices, and two debugger limits reset at every start

- **Root cause:** `SettingsStore.Load` reads `settings.json` field by field, and five settings that Preferences saves were never in that list: `density`, `showLauncherAtStartup`, `reopenLastSession`, `debugT2BufferCap` and `debugAutoStopIdleMinutes`. They were written but not read back, so each went back to its default the next time FireStudio started.
- **Fixed in `feature/beta-0-9-settings`:** all five are read (with the new settings). `SettingsStoreTests.EverySetting_IsSaved_AndReadBackAsItWas` walks every property of `AppSettings` and fails for any that does not come back, so a setting forgotten in `Load` is caught.

## 16. [x] Formatting or deleting SQL with an existing error marker throws an InvalidOperationException

- **Root cause:** `SqlTextEditor.HideIn` read the offsets of statement anchors deleted by AvalonEdit during a document replacement or removal.
- **Fixed in `codex/fix-sql-format-deleted-anchors`:** hide problems whose statement anchors were deleted before reading their offsets. Regression tests cover the Format command and undo, deleting statements with syntax and script problems, and retaining errors in untouched statements.

## 17. [x] Legacy UDFs open with an empty source editor

- **Root cause:** a legacy UDF stores its registration metadata and references a native library. FireStudio displayed the empty PSQL source field.
- **Fixed in `codex/fix-legacy-udf-viewer`:** the read-only function viewer shows the library and entry point, plus the actual declaration returned by the existing metadata extractor. Breakpoints are disabled for legacy UDFs. A temporary Firebird 3 database test verifies the declaration and ordinary PSQL functions are covered on both embedded engines.

## 18. [x] Microsoft Store taskbar logo displayed on an accent-color square

- **Root cause:** the installed 1.1.0.0 Store MSIX contained the transparent target-size PNGs with alternate-form qualifiers and a transparent manifest background, but lacked `resources.pri`, so Windows could not resolve the unplated variants.
- **Fixed in `codex/fix-msix-resource-index`:** `eng/package-msix.ps1` generates the manifest image resource index and verifies its unplated candidates. The owner visually confirmed a transparent taskbar flame on 2026-12-18 after installing a separate Windows 11 test MSIX with the same visual assets and manifest logo references. The unsigned production MSIX was built and its resource index checked.

## 19. [x] Unsaved SQL tabs and query builders are lost on quit (audit 1.2.1 #1)

- **Root cause:** `ShellViewModel.ConfirmExitAsync` only warned about unsaved SQL tabs and query builders in safe mode, assuming normal launches restore the last session. Because the default `StartupBehavior` is `ShowLauncher`, quitting with unsaved tabs discarded them without asking.
- **Fixed in `fix/unsaved-work-on-exit`:** `ConfirmExitAsync` now checks `!IsSafeMode && _settings.Current.StartupBehavior == StartupBehavior.RestoreLastSession`, prompting with `Exit_UnsavedTabsPrompt` (and ignoring file-run tabs) whenever the session will not be restored. Strings added to `Strings.resx` and `Strings.es.resx`. Tests: `ShellViewModelTests.ConfirmExit_DoesNotAskAboutSqlText_WhenTheSessionIsRestored`, `ConfirmExit_WithShowLauncher_AsksAboutUnsavedSqlTab`, `ConfirmExit_WithShowLauncher_AsksAboutQueryBuilderWithTables`, and `ConfirmExit_WithShowLauncher_DoesNotAskAboutUnchangedSqlTabOrFileRun`.

## 20. [x] Grid commit can silently save nothing (audit 1.2.1 #2)

- **Root cause:** `TableDataViewModel.CommitAsync` ignored `RowsAffected` from each `UPDATE` and `DELETE`. If another session modified the key or deleted the row after loading, Firebird updated 0 rows without error, the transaction committed, and the user's staged edits disappeared.
- **Fixed in `fix/grid-commit-row-check`:** `EditStatement` now carries `TargetsOneRow` (`true` for `TableEdit.Update` and `TableEdit.Delete`). `CommitAsync` checks `result.RowsAffected` for targeted statements; if it is anything other than `1`, it sets `ErrorMessage` to `TableData_RowChangedElsewhere` and returns so the transaction disposes and rolls back while keeping staged edits. Strings added to `Strings.resx` and `Strings.es.resx`. Tests: `TableEditTests`, `TableDataViewModelTests.Commit_WhenUpdateDoesNotAffectOneRow_RollsBackAndKeepsStagedEdits`, `Commit_WhenDeleteAffectsZeroRows_RollsBackAndKeepsStagedEdits`, and `TableEditingDatabaseTests.Commit_WhenRowDeletedByAnotherConnection_ShowsErrorAndRollsBackAllChanges`.

## 21. [x] Data pump "Clear target first" can empty a table without asking (audit 1.2.1 #3)

- **Root cause:** `DataPump.RunAsync` committed `DELETE FROM <target>` before copying a single row, committed each batch separately (so mid-run failures or cancellations left the target empty or half-filled), and ran on the main connections. `DataPumpViewModel.RunAsync` also never asked for confirmation on production targets or when clearing the target table.
- **Fixed in `fix/data-pump-safety`:** `DataPump.RunAsync` now opens dedicated attachments via `OpenAnotherAsync`, executes the optional clear and all batches in a single target transaction committed once at the end, checks cancellation per row, and renames `DataPumpProgress.BatchesCommitted` to `BatchesProcessed`. `DataPumpViewModel` now requires `IDialogService` (wired in `ShellViewModel`) and uses `ConfirmTyped` (typing the target table name) when targeting a production database or clearing the target first. Strings updated/added in `Strings.resx` and `Strings.es.resx`. Tests: `DataPumpDatabaseTests` (rollback on second-batch failure and rollback on cancel) and `DataPumpViewModelTests` (dedicated attachments, production/clear confirmations, and non-production no-prompt).

## 22. [x] Disconnect discards unsaved work without asking (audit 1.2.1 #4)

- **Root cause:** `ConnectionManager.ConfirmDisconnect` in `ShellViewModel` checked active debug runs and open SQL transactions, but never checked `IDatabaseDocument { HasChanges: true }` (such as staged grid edits or unapplied object editor changes), so `CloseDocumentsOf` closed and discarded them silently.
- **Fixed in `fix/disconnect-unsaved-work`:** `ConfirmDisconnect` now prompts with `Disconnect_DiscardTitle` / `Disconnect_DiscardPrompt` whenever any document of that connection has unsaved changes, and the duplicate prompt in `DisconnectForMaintenanceAsync` (now `internal` for direct testing) was removed so maintenance disconnects prompt once. Strings added to `Strings.resx` and `Strings.es.resx`. Tests: `ShellViewModelTests.Disconnecting_WithUnsavedTableEdits_AsksFirst_AndRespectsChoice`, `Disconnecting_WithNoUnsavedWork_DoesNotAsk`, and `DisconnectForMaintenance_WithUnsavedTableEdits_AsksOnceAndRespectsChoice`.

## 23. [x] Disconnecting while the database is busy can crash the app (audit 1.2.1 #5)

- **Root cause:** `DatabaseConnection::~DatabaseConnection` deleted the native `Connection*` immediately without coordinating with in-flight calls on `DatabaseConnection`, `DatabaseTransaction`, or `QueryCursor`, risking use-after-free on `Connection::Impl` and its mutex.
- **Fixed in `fix/bridge-dispose-race`:** `DatabaseConnection` now tracks active calls with a `System::Threading::Monitor` gate (`Enter`, `TryEnter`, `TryPinForCleanup`, `Leave`) and only deletes the native `Connection*` when `_disposed` is set and `_inFlight` drops to zero. `~DatabaseConnection` cancels and closes under its own refcount, `IsOpen`/`Cancel`/`Close` use `TryEnter`, cancellation registrations are disposed before `Leave()`, and `DatabaseTransaction`/`QueryCursor` guard native calls and cleanup through `_owner`. Tests: `DatabaseConnectionTests.Dispose_WhileMultipleQueriesRun_DoesNotCrash` and `Dispose_WhileTransactionExecutes_DoesNotCrash` (50 iterations each on embedded Firebird).

## 24. [x] Licensing can be bypassed with two environment variables or the clock (audit 1.2.1 #6)

- **Root cause:** `CreateLicenseService` read `FIRESTUDIO_LICENSE_URL` and `FIRESTUDIO_LICENSE_PUBLIC_KEY` even in Release builds, `LicenseServerOptions.Resolve` accepted arbitrary `http://` URLs, a missing `MachineGuid` fell back to the non-enforcing `LocalLicenseService`, and `ServerLicenseService` stopped checking in once a trial lease existed and never detected clock rollback.
- **Fixed in `fix/license-hardening`:** Release builds ignore licensing environment variables, `Resolve` accepts `http://` only for loopback hosts, missing `MachineGuid` returns `UnverifiedLicenseService` (locked with `License_MachineIdMissing`), and `ServerLicenseService` tracks `lastSeenAt` (UTC) to lock as `Unverified` on >1 day rollback while continuing to check in on refresh during trials and clearing `_trialLease` on `trial_ended`. Strings added to `Strings.resx` and `Strings.es.resx`. Tests: `LicenseServerOptionsTests` and `ServerLicenseServiceTests`.

## 25. [x] Production prompts missing in grid Commit, object editors, Drop table, script end Commit, and Designer Remove relationship (audit 1.2.1 #7 and #26)

- **Root cause:** Five write/destructive paths did not ask for production confirmation: `TableDataViewModel.CommitAsync`, `ObjectEditorViewModel.ApplyAsync`, `ShellViewModel.DropObjectAsync` (for tables), `ScriptRunner.EndAsync` (`EndChoice.Commit`), and `DatabaseDesignerViewModel.RemoveRelationshipAsync`.
- **Fixed in `fix/production-prompts`:** Added `Confirm` on production grid commits and non-destructive object editor applies, `ConfirmTyped` (typing the object/table name) on destructive production object editor DDL (`DROP`, `ALTER … DROP`, `ALTER … TYPE`) and production table drops, `ConfirmProductionCommitAsync` before committing on `EndChoice.Commit`, and a second production `Confirm` on Designer relationship removal. Strings added to `Strings.resx` and `Strings.es.resx`. Tests in `TableDataViewModelTests`, `ShellViewModelTests`, `ScriptRunnerTests`, and `DatabaseDesignerTests`.

## 26. [x] Read-only switched on for an open connection is not enforced (audit 1.2.1 #8)

- **Root cause:** Firebird enforces read-only transactions when the core connects, but `ExplorerViewModel.ToggleReadOnlyCommand` stayed enabled while connected and `ConnectionCoordinator.SetReadOnly` flipped the app-side `ActiveConnection.IsReadOnly` flag without reconnecting, leaving SQL editors and other paths able to write.
- **Fixed in `fix/read-only-toggle`:** `ToggleReadOnlyCommand` now requires the database to be saved and disconnected (`CanToggleReadOnly`), `RefreshCommands` updates it, `SetReadOnly` no longer mutates an open connection, and the disabled menu item explains "Disconnect to change read-only mode" (`Explorer_ReadOnlyDisconnectHint`). Strings added to `Strings.resx` and `Strings.es.resx`. Tests: `ExplorerViewModelTests.ToggleReadOnly_IsDisabledWhileConnected_AndEnabledWhileDisconnected` and `ConnectionCoordinatorTests.SetReadOnly_DoesNotChangeAnOpenConnection`.

## 27. [x] Production flag is lost when a database is opened without its saved profile (audit 1.2.1 #9)

- **Root cause:** `ConnectionCoordinator.Adopt` only read `IsProduction` from the passed `SavedConnection? profile`. Opening the same database via File → Open, shell `.fdb` association, an unsaved Connect dialog, or a stale recent entry opened it with `isProduction: false` and skipped production prompts.
- **Fixed in `fix/production-flag-matching`:** When `profile` is `null`, `Adopt` now matches saved connections using `DatabaseLocation.SameAs` (preferring any saved entry marked `IsProduction`) to preserve `SavedConnectionId`, `IsProduction`, and `EffectiveColorTag`, while keeping `IsReadOnly` equal to `session.Settings.ReadOnly`. Tests: `ConnectionCoordinatorTests.ConnectLocalFile_MatchingSavedProductionDatabase_InheritsProductionAndSavedId` and `ConnectNew_UnsavedMatchingSavedProductionRemote_InheritsProductionAndSavedId`.

## 28. [x] Closing a tab or quitting kills a running query before asking (audit 1.2.1 #10)

- **Root cause:** `ShellViewModel.CloseDocumentAsync` and `ConfirmExitAsync` executed `StopCommand` on running SQL tabs before asking the user, so cancelling the subsequent prompt did not restore the cancelled statement.
- **Fixed in `fix/close-running-query-prompt`:** Both methods now ask first (`SqlEditor_StopToClosePrompt`, `Exit_StopRunningOne`, `Exit_StopRunningMany`) and stop the running statement(s) only after confirmation. Strings added to `Strings.resx` and `Strings.es.resx`. Tests in `ShellViewModelTests`.

## 29. [x] Eleven duplicate atomic JSON writes used a fixed `.tmp` name (audit 1.2.1 #17)

- **Root cause:** Eleven stores wrote to `path + ".tmp"` before moving into place, risking temp-file collisions between concurrent writers, and three other savers repeated the unique-temp pattern inline.
- **Fixed in `fix/atomic-file-helper`:** Added `AtomicFile` (`WriteAllText`, `WriteAllLines`, `WriteAllTextAsync`) with a per-write GUID temp file and guaranteed cleanup, and replaced all 14 sites (`JsonListFile`, `SettingsStore`, `BreakpointStore`, `QueryHistory`, `ExplorerFavouritesStore`, `ObjectVersionHistory`, `SavedQueryStore`, `SavedQueryLocalStateStore`, `TableViewStateStore`, `LocalLicenseService`, `ServerLicenseService`, `MetadataViewModel`, `DatabaseCompareViewModel`, `SqlEditorViewModel`). Tests: `AtomicFileTests`.

## 30. [x] Startup file opening ignored and locked JSON stores crash or overwrite (audit 1.2.1 #11)

- **Root cause:** `SingleInstanceCoordinator` only started listening after the license check and modal launcher, dropping early file launches silently. `JsonListFile.Load` did not handle locked files (`IOException` / `UnauthorizedAccessException`), and `SavedConnections` / `RecentConnections` did not catch write errors.
- **Fixed in `fix/single-instance-startup`:** `SingleInstanceCoordinator` now starts listening immediately with a thread-safe argument buffer drained by `AttachHandler` once the main window is shown, and secondary launches notify with `Startup_ForwardFailed` if forwarding fails. `JsonListFile` retries locked reads, sets `IsReadOnly` without moving to `.bad`, skips saves while read-only, and exposes `TrySave` used by `SavedConnections` and `RecentConnections`. Strings added to `Strings.resx` and `Strings.es.resx`. Tests: `SingleInstanceCoordinatorTests` and `SavedConnectionsTests`.

## 31. [x] Grid "Load more" can skip or repeat rows and trailing `--` comments disable `ROWS` (audit 1.2.1 #12)

- **Root cause:** `TableQuery.BuildSelect` emitted no `ORDER BY` when unsorted, no tie-breaker when sorting on non-unique columns, and appended the raw filter inline so a trailing `--` comment swallowed `ORDER BY` and `ROWS`.
- **Fixed in `fix/grid-paging-order`:** `TableQuery.Build`/`BuildSelect` now wraps filters in `(\n...\n)`, appends primary key columns as a deterministic tie-breaker, and falls back to `rdb$db_key` for tables without a primary key (views stay unordered). Updated all three callers in `TableDataViewModel`. Tests: `TableQueryTests` and `TableEditingDatabaseTests.FilterWithTrailingLineComment_StillAppliesRowsClause`.

## 32. [x] New sequences on Firebird 3 databases start one step too high (audit 1.2.1 #13)

- **Root cause:** `GeneratorEditorViewModel` always emitted `START WITH CurrentValue + Increment` (Firebird 4+ semantics). On Firebird 3 (ODS 12), `START WITH` is the current value and the first `NEXT VALUE FOR` returns `START WITH + INCREMENT`, so new sequences started one step too high. `SchemaObjectDdl.GeneratorCreate` also copied `RDB$INITIAL_VALUE` verbatim across ODS 12/13 sync scripts.
- **Fixed in `fix/fb3-sequence-start`:** `GeneratorEditorViewModel` now uses `CurrentValue` on ODS < 13 and `CurrentValue + Increment` on ODS >= 13. Added `SchemaObjectDdl.GeneratorCreate(generator, sourceOdsMajor, targetOdsMajor)` (keeping the single-argument overload) to adjust `start with` by one increment across ODS 12 ↔ 13+, and wired `SyncScriptGenerator` to pass `source.OdsMajor` and `target.OdsMajor`. Tests: `GeneratorEditorViewModelTests.New_OnOds12_UsesCurrentValueAsStartWith`, `SchemaComparerTests.GeneratorCreate_AdjustsStartWithAcrossOdsVersions`, `SyncScript_AdjustsSequenceStartWithAcrossOdsVersions`, and `SchemaCompareDatabaseTests.NewSequence_OnOds12Fixture_ReturnsOneOnFirstNextValue`.

## 33. [x] Schema compare blocks the main database sessions (audit 1.2.1 #15 step 1)

- **Root cause:** `DatabaseCompareViewModel.CompareAsync` loaded both schemas over the source and target connections' main sessions, blocking the explorer, grids, and completion while catalog reads ran.
- **Fixed in `fix/schema-compare-speed`:** `CompareAsync` now opens dedicated attachments via `OpenAnotherAsync` for both source and target and disposes them when the comparison finishes (bulk catalog loading in core remains a roadmap item). Tests: `DatabaseCompareViewModelTests.Compare_UsesDedicatedAttachments_SoMainSessionStaysUnblocked` and updated `Compare_PopulatesDiffs_UpdatesScriptOnToggleAndOptions_WithoutReloading`.

## 34. [x] Script log shows passwords that query history hides (audit 1.2.1 #16)

- **Root cause:** `ScriptRunner.RedactCredentials` only redacted `CONNECT`, `CREATE DATABASE`, and malformed commands, leaving `PASSWORD '…'` values from statements such as `CREATE USER` or `ALTER USER` visible in the script log, exported logs, and first-failure summary.
- **Fixed in `fix/script-log-redaction`:** All non-`CONNECT`/`CREATE DATABASE`/`Malformed` statements now pass through `SqlRedaction.Redact` before being stored in `_log` or `_firstFailure`. Tests: `ScriptRunnerTests.CreateUserPassword_IsRedactedInLogAndExport` and `CreateUserPassword_WhenStatementFails_IsRedactedInFirstFailure`.

## 35. [x] Auto-update manifest is unsigned (audit 1.2.1 #14)

- **Root cause:** `UpdateService.Parse` read `version`, `url`, and `sha256` directly from unsigned `latest.json`, so compromising the update host would allow distributing an arbitrary installer.
- **Fixed in `fix/signed-updates`:** Extracted shared Ed25519 token verification into `Ed25519Token.Verify` and reused it from `LeaseVerifier`. `UpdateService.Parse` now requires a valid Ed25519 `signed` token verified against `UpdateService.UpdatePublicKey` (empty fail-closed placeholder until the release keypair is generated, with an optional constructor override for tests) and reads `version`, `url`, and `sha256` only from the verified payload. `eng/package-installer.ps1` now signs `latest.json` when `-SigningKeyPath` or `FIRESTUDIO_UPDATE_PRIVATE_KEY` is supplied. Tests: `UpdateTests` (valid, tampered, missing `signed`, wrong key, empty/null key) and `ServerLicenseServiceTests`.

## 36. [x] Duplicate quoting helpers and dead commit error branch (audit 1.2.1 #18 and #19)

- **Root cause:** CSV quoting was duplicated in `ScriptLogExport` and `ScriptOutput`, identifier quoting was duplicated in `PsqlInstrumenter`, `DebugTarget`, and `DebuggerViewModel`, and `SqlEditorViewModel` had an unreachable `Strings.SqlEditor_TransactionLost` branch inside `catch (CoreException ex)`.
- **Fixed in `fix/cleanup-duplicates`:** Made `ResultExport.Field` `internal` and reused it in `ScriptLogExport` and `ScriptOutput` (preserving empty/`NULL` quoting); routed `PsqlInstrumenter.Quote`, `DebugTarget`, and `DebuggerViewModel.LoadRowAsync` through `TableQuery.Quote`; simplified `SqlEditorViewModel` to `ErrorMessage = ex.Message;` and deleted unused `SqlEditor_TransactionLost` from `Strings.resx` and `Strings.es.resx`. Verified with existing `ResultExportTests`, `ScriptLogExportTests`, `ScriptRunnerOutputTests`, `SqlEditorViewModelTests`, and `LocalizationTests`.

## 37. [x] Editing a grid cell back to its original value still marks the row dirty (audit 1.2.1 #20)

- **Root cause:** `TableRow`'s indexer setter always added the column index to `_dirty` when the value changed from its previous value, even when restored to the originally loaded value (and compared `byte[]` by reference).
- **Fixed in `fix/table-row-dirty-check`:** Added `ValueEquals` (content comparison via `SequenceEqual` for `byte[]`) and removed the column index from `_dirty` when the new value matches `_original[index]`. Tests: `TableDataViewModelTests.EditingCellBackToOriginalString_ClearsDirtyAndPendingChanges` and `EditingCellBackToOriginalBytes_ClearsDirtyAndPendingChanges`.

## 38. [x] Large `NUMERIC`, `INT128`, and `DECFLOAT` values are silently rounded in the bridge (audit 1.2.1 #21)

- **Root cause:** `QueryResultConversion.cpp` converted any core `Decimal` text that `System::Decimal::TryParse` accepted, even though `TryParse` silently rounds values beyond 28–29 significant digits. `TableComparison` had worked around this by casting exact numeric columns to `VARCHAR(100)`.
- **Fixed in `fix/exact-decimals`:** `QueryResultConversion.cpp` now returns `System::Decimal` only when `parsed.ToString(CultureInfo::InvariantCulture)` equals the original text, keeping exact text otherwise. Removed the `VARCHAR(100)` cast workaround from `TableComparison` and updated `ExtractKey`/`ValuesEqual`/`ValidateProjection` to accept both `decimal` and `string`. Tests: `DatabaseConnectionTests.ExactNumbers_BeyondDecimalPrecision_StayExactText` and existing `TableComparisonDatabaseTests.HighPrecisionNumbers_DetectDifferencesBeyondDecimalPrecision`.

## 39. [x] Partial indexes lose their `WHERE` condition (audit 1.2.1 #22)

- **Root cause:** `describe_index` in core did not read `RDB$INDICES.RDB$CONDITION_SOURCE`, `IndexDefinition` lacked a `condition` field, `SchemaObjectDdl.IndexCreate` never emitted `where`, and `SchemaComparer` / `SyncScriptGenerator` ignored the condition.
- **Fixed in `fix/partial-index-and-identity-ddl`:** Added `IndexDefinition::condition` in core (gated on ODS >= 13.1 via `strip_keyword(trim(...), "WHERE")`) and `Condition` in bridge. Updated `SchemaObjectDdl.IndexCreate`, `SchemaComparer.CompareIndex` / `IndexWarnings`, and `SyncScriptGenerator` (`IndexStructureChanged` and skipping partial indexes on target ODS < 13.1 with a comment/warning). Added `DatabaseSchemaSnapshot.OdsMinor`. Tests in `schema_tests.cpp` and `SchemaComparerTests`.

## 40. [x] `GENERATED ALWAYS` identity columns come out as `GENERATED BY DEFAULT` (audit 1.2.1 #23)

- **Root cause:** Core reduced `RDB$IDENTITY_TYPE` to a bool without reading `RDB$INITIAL_VALUE` or `RDB$GENERATOR_INCREMENT`, and `SchemaObjectDdl.ColumnDefinitionSql` always emitted `generated by default as identity`. `SchemaComparer` also ignored identity mode, start, and increment differences.
- **Fixed in `fix/partial-index-and-identity-ddl`:** Added `identity_always`, `identity_start`, and `identity_increment` in core (joining `rdb$generators` on `rf.rdb$generator_name`) and mirrored them in bridge (defaulting start/increment to `1`). Added shared `SchemaObjectDdl.IdentityClause` (with ODS 12 downgrade to `by default`), threaded `targetOdsMajor` into `TableCreate`/`Table`/`ColumnDefinitionSql`, and updated `SchemaComparer` to diff identity options and warn when downgrading `ALWAYS` to ODS 12. Tests in `schema_tests.cpp` and `SchemaComparerTests`.

## 41. [x] Pausing or stopping a breakpoint query leaves the debugger running (audit 1.2.1 #24)

The debugger now handles cancellation of both condition and logpoint queries. Pause returns to a resumable state and Stop completes rollback. Caller cancellation still propagates. Four fake-run tests interrupt queries in flight.

## 42. [x] Limited history shows live values under past step numbers (audit 1.2.1 #25)

The trace returns the live step in limited mode. The timeline follows it and disables browsing, stepping back and replaying variable edits. Trace and view model tests cover both the step number and command availability.

## 43. [x] Stepping onto a breakpoint skips a hit (audit 1.2.1 #27)

The debugger counts each breakpoint step as it enters the trace, independently of the reason for stopping. Both embedded engines now stop on pass three after stepping onto pass one.

## 44. [x] Debugger skips warnings for dynamic SQL and identity inserts (audit 1.2.1 #28)

The launch dialog warns when SQL is built at run time and when an insert can advance an identity sequence. The scanner distinguishes literals from concatenation and checks insert targets alongside trigger metadata. Parser and launch tests cover both cases.

## 45. [x] Database reports show formulas as defaults and omit identity generation (audit 1.2.1 #29)

Reports use the same computed and identity clauses as schema DDL. Embedded Firebird 3 and 5 tests check custom starts, generation modes and domain defaults.
