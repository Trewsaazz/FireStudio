# Adding a feature

Most features need something new from the database and a new piece of UI. They are built bottom
up, one layer at a time, each with its own tests. The primary key lookup that inline data editing
needed is a small, complete example: `get_primary_key_columns` in the core →
`DatabaseConnection.GetPrimaryKeyColumns` in the bridge → `IDatabaseSession.GetPrimaryKeyColumnsAsync`
in the app → `TableDataViewModel.IsEditable`.

Not every feature touches every layer. If the data can already be fetched with `ExecuteAsync`,
start at step 4.

Before adding anything, check it doesn't exist yet: `graphify def NAME` finds a type or member,
`graphify query "..."` finds the code around an idea (see [README.md](README.md#the-code-graph)).

## 1. Core: the database logic

- Declare the function or type in a public header under `src/FireStudio.Core/include/firestudio/core/`,
  with a comment saying what it returns and what it throws.
- Implement it in `src/FireStudio.Core/src/`. If it needs Firebird's API directly (not just SQL), put
  that part under `src/firebird/`. Never include Firebird headers from a public header.
- Throw `firestudio::core::Error` with the right `ErrorKind` and a message a user can read.
- Test it in `tests/FireStudio.Core.Tests/<area>_tests.cpp` against a real database
  (`test_support::TempDatabase`). New test files must be added to `FireStudio.Core.Tests.vcxproj`.

## 2. Bridge: expose it to .NET

- Add a method to the matching ref class (or a new ref class that mirrors a new core type).
- Convert arguments, call the core, convert the result. Nothing else.
- Wrap the call: `try { … } catch (const std::exception& e) { throw ToManagedException(e); }`.
- New `.cpp`/`.h` files go into `FireStudio.Bridge.vcxproj`.

## 3. App: the session interface

- Add an `async` method to `IDatabaseSession` (or `IDatabaseTransaction`) in
  `Connections/IDatabaseSession.cs`, documenting what it throws.
- Implement it in `FirebirdConnector` with `Task.Run(() => connection.Method(...), cancellationToken)`
  so it never blocks the UI thread.
- Add it to `FakeSession` in `tests/FireStudio.App.Tests/Support/Fakes.cs`, configurable by tests.
- Optionally test the bridge end to end in a `*DatabaseTests.cs` class in the `CoreRuntimeTests`
  collection.

## 4. App: view model and view

- Create `Features/<Name>/` with `<Name>ViewModel.cs` and `<Name>View.xaml`.
  - A tab in the central area derives from `DocumentViewModel`, a side panel from `ToolViewModel`.
  - Use `[ObservableProperty]` and `[RelayCommand]`; `await` session calls and catch
    `CoreException` to show `ex.Message` inline. Let anything else reach the `ErrorHandler`.
- Register the view in `Shell/PaneTemplates.xaml` with a `DataTemplate` for the view model type.
- Open it from `ShellViewModel` (or register a tool panel in `App.xaml.cs` and `ShellViewModel.Tools`).
- App-wide actions become commands in `CommandRegistry` (`ShellViewModel.RegisterCommands`) and
  are bound by id in XAML: `{Binding Commands[my.command]}`.
- Put every string in `Resources/Strings.resx` with a prefix for the area.
- Take every colour, font and size from `Theming/` through `DynamicResource` (`Brush.*`, `Font.*`,
  `FontSize.*`, `Text.*` styles). Missing a colour? Add it to both palettes, by its role, not its
  look. Windows use `Style="{DynamicResource Window.Base}"`. `ThemeRulesTests` catch literals.
- Icons: `<theming:Icon Glyph="{DynamicResource Icon.Name}" />`. A new one is a Lucide SVG copied to
  `third_party/lucide/icons` plus `./eng/generate-icons.ps1` (see `third_party/lucide/README.md`).
- Need a dialog or confirmation? Add it to `IDialogService` (and `FakeDialogService`).
- A document that works on one database implements `Shell/IDatabaseDocument`, so it closes when
  its connection does.
- An editor for another kind of object: derive from `ObjectEditorViewModel` (load, reset for a
  new one, build the statements), add a form `UserControl` and its `DataTemplate` in
  `ObjectEditorView.xaml`, and add the type to `ObjectEditors`. Test the statements with the
  fakes and Apply against a real database in `ObjectEditorDatabaseTests`.

## 5. Tests

- View model tests in `tests/FireStudio.App.Tests/Features/…` using the fakes.
- For views with code-behind logic, build the view on an STA thread with `Sta.Run` (see
  `Features/TableData/TableDataViewTests.cs`) so XAML and binding mistakes fail in tests.
- Run everything: `eng\build.cmd Debug` then `./eng/run-tests.ps1 -Configuration Debug`.

## 6. Finish

- Tick the item in [roadmap.md](roadmap.md), only once its acceptance criteria are met.
- Update [architecture.md](architecture.md) and [project-layout.md](project-layout.md) if the change
  moved responsibilities or files.
- Refresh the code graph (`/graphify . --update`) after substantial changes.
- Work on a branch (`feature/<name>`), one commit per layer or logical step, and merge when the
  build and every test pass.
