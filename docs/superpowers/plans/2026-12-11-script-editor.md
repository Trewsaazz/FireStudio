# Script Executive, Milestone 3 (SQL Editor) Implementation Plan

**Goal:** Integrate the UI-free script engine into the SQL editor (`Run Script` F5, `Run from Caret` Shift+F5, `Continue` Ctrl+F5, per-tab & Preferences script options, `Results 1…N` tabs & virtualized `Log` tab, Pause/Edit/Retry banner, anchored gutter marks & F8 failure navigation, live progress, taskbar progress & background flash) while preserving existing `Run` (`Ctrl+Enter` / `F9`) behaviour.

**Spec:** `docs/superpowers/specs/2026-12-07-script-executive-design.md`

---

## Phases

- [x] **Phase 0: Plan Record & Baseline Verification**
  - Save plan checklist to `docs/superpowers/plans/2026-12-11-script-editor.md`.
  - Verify `git status -sb`, `cmd /c "eng\build.cmd Debug x64"`, and `./eng/run-tests.ps1 -Configuration Debug`.

- [x] **Phase 1: Engine & Formatting Prerequisites (UI-Free)**
  - `ScriptAnalyzer.AnalyzeAsync`: optional `ScriptPosition? startAt = null`.
  - `IScriptHost.OnStatementStarting(int ordinal, ScriptStatement statement)` + `ScriptRunner` hook & `startAt` pass-through.
  - `ScriptSummaryFormatter` & `ScriptLogExport` in `Features/Scripts/` (UI-free).
  - `SqlScript.FindStartFromCaret(string text, int caret)` preserving `SET TERM`.
  - `Strings.resx` entries and unit tests.

- [x] **Phase 2: Preferences Defaults & Per-Tab Script Options**
  - `AppSettings` & `SettingsStore`: 7 script defaults with clamping & backwards compatibility.
  - `ScriptOptionChoices` & `ScriptTabOptions` on `SqlTabState` (`session.json`).
  - `PreferencesViewModel` & `PreferencesDialog.xaml` 3rd page (`ScriptsPage`, leaving `EditorPage` untouched).
  - `SqlEditorViewModel` per-tab options, `ApplyScriptDefaults`, `ResetScriptOptionsCommand`, `ShellViewModel` sync.
  - Tests (`SettingsStoreTests`, `PreferencesViewModelTests`, `PreferencesDialogTests`, `SqlEditorViewModelTests` / `ShellViewModelTests`).

- [x] **Phase 3: Results Tabs, Log Model & Full Script Execution in `SqlEditorViewModel`**
  - `ScriptResultTab`, `ScriptLogRow`, `SqlResultsTabItem`, `ScriptEditorEvents`.
  - `SqlEditorViewModel` & `SqlEditorViewModel.Run.cs`: `RunScriptCommand`, `RunFromCaretCommand`, `ContinueCommand`, Pause/Retry/Skip/SkipAll/Stop, `OutputTabs` (max 20 results + Log), `FilteredLogRows`, `SaveLogCommand`, `ActivateLogRow`, `IsEditorReadOnly`, `ProgressValue`/`ProgressText`, `WhenRunFinished`.
  - Tests (`SqlEditorScriptRunTests`, `SqlEditorScriptRunDatabaseTests` on Engine13 & Engine12) + all existing `SqlEditor` tests green.

- [x] **Phase 4: Anchored Gutter Marks, Script Failure `F8` Navigation & Anchors (`SqlTextEditor`)**
  - `ScriptGutterMargin` (`Running`, `Succeeded`, `Failed`, `Skipped` shapes + colours on `TextAnchor`s, hover tooltips).
  - `Theming/Controls/SqlEditor.xaml` mark brush setters.
  - `SqlTextEditor`: `_scriptProblems` separate from `_checker`, `F8` / `Shift+F8` navigation, `BeginPauseEdit` / `ReadPausedStatementText` / `EndPauseEdit`, `SetContinueAnchor` / `GetContinuePosition` / `ClearContinueAnchor`.
  - `SqlEditorGutterAndNavigationTests` + `ThemeRulesTests`.

- [x] **Phase 5: SQL Editor View (`SqlEditorView.xaml` & `SqlEditorView.xaml.cs`)**
  - Toolbar buttons (`RunScriptButton`, `ScriptOptionsButton`, `ContinueButton`), `ScriptOptionsPopup` flyout, `PauseBanner`, `RunProgressBar`, `OutputTabsControl`, `LogPanel` & virtualized `LogGrid`, preserving all existing `x:Name`s.
  - Multi-theme view tests in `SqlEditorViewTests` + `ThemeRulesTests` + `ControlGalleryTests`.

- [x] **Phase 6: Shell Commands, Query Menu, Taskbar Progress & Background Flash**
  - `WindowProgressState`, `ShellViewModel` commands (`sql.runScript`, `sql.runFromCaret`, `sql.continueScript`), taskbar progress aggregation, `AttentionRequested`, `OpenFileAtLineRequested`, `CloseDocumentAsync` awaiting stopped runs.
  - `MainWindow.xaml` & `MainWindow.xaml.cs`: Query menu items, `TaskbarItemInfo`, `FlashWindowEx`.
  - `ShellViewModelTests` & `MainWindowTests`.

- [x] **Phase 7: Documentation & Full Solution Verification**
  - Update `docs/architecture.md`, `docs/project-layout.md`, `roadmap.md`.
  - Build and test both **Debug** and **Release** (`eng\build.cmd` + `eng\run-tests.ps1`).

- [x] **Ship**
  - Merged `script-executive-feature` into `main` (`9be4089`), pushed `origin/main`, and deleted `script-executive-feature`.
