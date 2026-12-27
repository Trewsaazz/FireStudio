# Project layout

Where everything lives. For how the parts work together, see [architecture.md](architecture.md).
To find a single type or member, `graphify def NAME` is faster than this page
(see [README.md](README.md#the-code-graph)).

```
FireStudio/
├── FireStudio.sln                      Solution: 3 products + 1 tool + 2 test projects, x64 only
├── global.json                     Pins the .NET SDK
├── README.md                       What FireStudio is, building, running the tests
├── AGENTS.md                       Rules for AI coding agents (start there, then docs/README.md)
├── LICENSE                         PolyForm Noncommercial 1.0.0
├── logos/                          Transparent brand master and MicrosoftStore/ listing artwork and package assets
├── .graphifyignore                 What the local code graph skips (graphify-out/, not checked in)
├── docs/                           Every project document; the index is docs/README.md
│   ├── README.md                   Index: which doc answers what, and how to use the code graph
│   ├── architecture.md             How the layers work together, threading, errors, logging, tests
│   ├── project-layout.md           This file
│   ├── adding-a-feature.md         The layer-by-layer recipe
│   ├── theme.md                    Design specification (code comments cite its sections by number)
│   ├── theme-collection.md         Draft of the fifteen collection themes (implemented)
│   ├── theme-collection-accessible.md  The ten accessible themes (implemented)
│   ├── roadmap.md                  What's done and what's next, phase by phase
│   └── known-bugs.md               Runtime bugs found while testing; fixed before new features
├── eng/                            Build and test tooling
│   ├── FireStudio.Cpp.props            Shared C++ settings (C++20, /W4, warnings as errors)
│   ├── Firebird.props              Pinned Firebird kits (5 and 3.0), URLs, SHA-256, shipped runtime files
│   ├── Firebird.targets            Downloads and verifies the kits, prepares the bundled isql executable
│   ├── firebird.conf               FireStudio's shipped engine providers and shared embedded mode
│   ├── isql-utf8.manifest           UTF-8 arguments for the bundled Firebird metadata extractor
│   ├── build.cmd                   Finds Visual Studio and builds the solution from any shell
│   ├── generate-icons.ps1          Regenerates Theming/Icons.xaml from third_party/lucide/icons
│   ├── generate-tokens.ps1         Regenerates Theming/Palettes/*.xaml and Metrics.xaml from Theming/design-tokens.json (-Check, -Report)
│   ├── generate-fonts.ps1          Builds FireStudio's static Google Sans Flex faces with fontTools
│   ├── generate-app-icon.ps1       Generates the app icon and reusable logos from Assets/FireStudioLogo.png
│   ├── package-installer.ps1      Builds the setup .exe, stages the public update key and signs latest.json when configured
│   ├── installer/FireStudio.iss    The Inno Setup script it compiles
│   ├── package-msix.ps1            Builds the Microsoft Store package FireStudio_<version>_x64.msix (-TestSign makes a self-signed one for local tries)
│   ├── msix/AppxManifest.template.xml  Its manifest: identity from Partner Center, x64, runFullTrust
│   ├── msix/priconfig.xml           MakePri configuration for the manifest's scaled and unplated icon assets
│   ├── make-test-databases.ps1     Rebuilds tests/fixtures with Firebird 3.0 and 4.0 (by hand only)
│   ├── run-tests.ps1               Runs both test suites against an existing build
│   ├── snapshots.ps1               Renders screens to artifacts/snapshots/<Theme>/<screen>.png (docs/snapshots.md)
│   └── start-test-server.ps1       Starts a Firebird server from the kit (network tests)
├── .github/workflows/build.yml     CI: build Debug + Release, run tests, upload the app
├── third_party/firebird/<ver>/     Downloaded Firebird 5 kit (not checked in)
├── third_party/firebird-engine12/<ver>/  Downloaded Firebird 3.0 kit, source of Engine12 (not checked in)
├── third_party/fonts/              Google Sans Flex, Inter and JetBrains Mono (OFL), embedded into the app
├── third_party/lucide/             The Lucide icons the app uses (ISC), source of Theming/Icons.xaml
├── third_party/avalondock/         Licence of the AvalonDock templates adapted in Theming/Docking.xaml
│
├── src/
│   ├── FireStudio.Core/                Native C++20 static library: all database logic
│   ├── FireStudio.Bridge/              C++/CLI DLL: .NET wrapper around the core
│   ├── FireStudio.App/                 WPF application (FireStudio.exe)
│   ├── FireStudio.Palettes/            Shared palette derivation and validation for the app and generator
│   └── FireStudio.DesignTokens/        Console tool: generates built-in XAML palettes and metrics (not shipped)
│
└── tests/
    ├── FireStudio.Core.Tests/          doctest executable for the core
    ├── FireStudio.App.Tests/           xUnit v3 executable for the app and bridge
    └── fixtures/                   Firebird 3.0 (ODS 12.0) and 4.0 (ODS 13.0) test databases, sample.sql
```

Build output goes to `x64/<Configuration>/` for the C++ projects and to
`src/FireStudio.App/bin/x64/<Configuration>/net10.0-windows/` for the app (with the bridge, the core's
dependencies and the Firebird runtime copied next to `FireStudio.exe`).

## src/FireStudio.Core

```
FireStudio.Core/
├── include/firestudio/core/            Public API: the only headers the bridge may include
│   ├── connection.h                ConnectionParameters, Connection, Transaction, DatabaseInfo
│   ├── query.h                     Value, ColumnKind, Column, QueryResult, QueryOptions, Parameters
│   ├── metadata.h                  ObjectType, DatabaseObject, list_objects, search_metadata, get_primary/foreign_key_columns
│   ├── schema.h                    describe_* for the object editors, get_schema_outline for completion and the query builder
│   ├── properties.h                DatabaseProperties, get_database_properties
│   ├── runtime.h                   initialize()
│   ├── error.h                     Error, ErrorKind
│   ├── log.h                       LogLevel, set_log_sink, log
│   └── version.h                   version()
└── src/
    ├── connection.cpp              Attach/create, DPB building, Connection and Transaction
    ├── metadata.cpp                System-table queries behind the explorer
    ├── runtime.cpp                 Loads the client library
    ├── log.cpp, version.cpp
    └── firebird/                   The only code that includes Firebird's headers
        ├── client.h/.cpp           Loads fbclient.dll, holds IMaster/IUtil/IProvider
        └── statement.h/.cpp        Prepare, bind "?" parameters, execute, fetch and convert rows
```

## src/FireStudio.Bridge

```
FireStudio.Bridge/
├── CoreRuntime.h/.cpp              Initialize/Shutdown, forwards core log messages to a delegate
├── CoreInfo.h/.cpp                 Core version
├── DatabaseConnection.h/.cpp       ConnectionSettings, DatabaseDetails, DatabaseObjectInfo, ExecutionPlanData, DatabaseConnection
├── DatabaseTransaction.h/.cpp      DatabaseTransaction
├── QueryResultData.h               ResultColumnKind, ResultColumn, QueryResultData
├── QueryResultConversion.h/.cpp    Core QueryResult -> QueryResultData (value by value)
├── CoreException.h                 CoreException, CoreErrorKind
├── CoreErrors.h                    ToManagedException(std::exception)
└── Interop.h                       UTF-8 <-> System::String
```

## src/FireStudio.App

```
FireStudio.App/
├── App.xaml/.cs                    Startup/shutdown, dependency injection, logging setup
├── MainWindow.xaml/.cs             Menu, docking manager, key bindings from the command registry
├── Assets/                         Source logo and Windows icon; the transparent UI mark comes from logos/FireStudio.png
├── Commands/                       AppCommand, CommandRegistry, Keymaps (presets, overrides, gesture parsing)
├── Connections/                    Everything about open and remembered databases
│   ├── AtomicFile.cs               Unique temporary writes and atomic replacement for settings, stores and exports
│   ├── IDatabaseSession.cs         IDatabaseSession, IDatabaseTransaction, IDatabaseConnector
│   ├── FirebirdConnector.cs        The real implementation over the bridge (Task.Run per call)
│   ├── FirebirdMetadata.cs         Runs the bundled isql extractor with the session's connection settings
│   ├── ScriptDatabases.cs          CONNECT, CREATE DATABASE and typed-confirmation DROP for scripts
│   ├── ConnectionManager.cs        ActiveConnection (including observed routine calls), ConnectionManager (all open sessions)
│   ├── CheckerConnection.cs        Shared attachment for SQL checks, estimated plans and metadata searches
│   ├── SchemaCache.cs              A database's schema outline for SQL completion, kept until DDL
│   ├── ConnectionCoordinator.cs    Connect workflows (new, saved, recent, a local .fdb file)
│   ├── ConnectionTransport.cs      Optional SSH jump-host forward (pinned host key) that owns the tunnel for a session
│   ├── SavedConnection(s).cs       Saved connections list
│   ├── RecentConnections.cs        Recently used list
│   ├── ConnectionStore.cs, JsonListFile.cs   JSON files under %APPDATA%\FireStudio
│   ├── AppDataFolder.cs            Selects the profile or portable data root and migrates legacy profile data
│   ├── CredentialProtector.cs      DPAPI password encryption
│   └── DatabaseNames.cs            Display names for databases
├── Diagnostics/                    ErrorHandler, LogFiles, CoreLogForwarder, OutputPanelLoggerProvider
├── Features/                       One folder per feature: view + view model + helpers
│   ├── BlobEditor/                 Value viewer/editor dialog: BlobContent (image detection, hex dump)
│   ├── Connect/                    Connection manager window (profiles, search, test, route view), shared profile editor and Connect dialog (+ shared converters)
│   ├── DatabaseProperties/         Read-only properties document of an open database (Alt+Enter)
│   ├── DatabaseDocumentation/      Schema report renderer, document view and model, WebView2 preview and PDF export
│   ├── DatabaseDesigner/           ER document and inspector, schema graph layout and drawing surface
│   ├── Security/                   Account and role editor, permission catalog, access diagram and grant/revoke SQL
│   ├── Maintenance/                Firebird utility runner, offline maintenance, secondary files and Windows instances
│   ├── Monitoring/                 MonitorViewModel (read-only snapshots and polling), Active Transactions, SQL Monitor, Database Statistics, GstatReport, IndexUsageEvidence, Code Analyzer, and the trace viewer shared by SQL Monitor and the standalone Trace Viewer
│   ├── SqlEditor/                  SQL editor tabs: lexer, statement splitter, AvalonEdit control, SqlMultiCursor, SqlLineTools, BookmarkMargin, GoToLineDialog, ScriptGutterMargin, completion, SqlParameterInfo, SqlEditorViewModel.Run.cs adapter, ScriptOptionChoices, ScriptResultTab, ScriptLogRow, SqlResultsTabItem, ScriptEditorEvents, the Run Script File document, and ExecutionPlanViewModel/Dialog
│   ├── SavedQueries/               Saved & Shared Queries Library: SavedQueryStore, SavedQueryLocalStateStore, SavedQueryClassifier, BuiltInStarterQueries, SharedQueryFileCodec, SharedQueryLibrary, SharedLibraryWatcher, QueryBundleSerializer, SavedQueriesViewModel/View, MultiDbQueryResultViewModel/View, and Save/Shared/Revision/MultiDb dialogs
│   ├── Scripts/                    UI-free engine: DatabaseLocation, HarmlessErrors, ScriptAnalyzer, ScriptCommand(s), ScriptFileEncoding (BOM / strict UTF-8 / SET NAMES / ANSI detection), ScriptLogEntry, ScriptLogExport, ScriptOptions, ScriptOutput (OUTPUT CSV writer), ScriptOutputFile (checkpointed output file), ScriptReader, ScriptRunFiles (held input handles and revisions), ScriptRunOutcome, ScriptRunner, ScriptSource, ScriptStatement, ScriptSummaryFormatter, SessionScriptConnection, StatementFeed and IScriptHost/IScriptConnection
│   ├── QueryBuilder/               Query builder tabs: QueryModel, QuerySql, the canvas (QueryCanvas, JoinLayer), session store
│   ├── SchemaCompare/              Schema comparer document: DatabaseSchemaSnapshot, DatabaseSchemaLoader, SchemaObjectDdl, SchemaCompareModels, SchemaComparer, SyncScriptGenerator, DatabaseCompareViewModel/View
│   ├── TableDataCompare/           Read-only table comparison: TableComparison (metadata, snapshots, row diff), TableDataCompareViewModel/View
│   ├── Debugger/                   Stored procedure, function, package & trigger debugger: Psql/ (PsqlParser, PsqlAst, PsqlExpressions, PsqlScopes), Instrumentation/ (PsqlInstrumenter, RoutineSource, TypeResolver, SideEffectScanner, SourceMap, InstrumentedBlock), Trace/ (DebugTrace, DebugValue, TraceEvent, TraceComparison), Triggers/ (TriggerFiringPlanner), DebugSession, DebuggerService, DebuggerViewModel/View, DebugTarget, DebugErrorExplainer, ExpressionEvaluator, DebugLaunchViewModel/Dialog, BreakpointDialog, SetValueDialog, GeneratedSqlDialog, BreakpointStore/Resolver/Margin, PsqlSourceDocumentViewModel/PsqlSourceView, IDebuggableDocument
│   ├── Dependencies/               Bottom panel: what the selected object uses and what uses it
│   ├── CommandPalette/             Command palette (`Ctrl+K`) and Quick Open (`Ctrl+P`): FuzzyMatcher, CommandPaletteObjectIndex, overlay view
│   ├── Explorer/                   Database tree: DatabaseNode, ObjectFolderNode, ObjectNode, FavouritesFolderNode, FavouriteQueryNode, ExplorerFavouritesStore
│   ├── FindInTabs/                 Find and replace across all open SQL/PSQL tabs (FindInTabsEngine, FindInTabsViewModel/View)
│   ├── Metadata/                   DDL extraction, clipboard and file export, metadata search and result navigation
│   ├── ObjectEditor/               Object editors: ObjectEditorViewModel (base), one view model + form per type (including ProcedureEditorViewModel/ProcedureForm, TriggerEditorViewModel/TriggerForm, PsqlBodyBinding), Ddl
│   ├── TableData/                  Table grid, per-table column layout (TableViewStateStore), snapshot CSV export and transactional CSV import
│   ├── Preferences/                Settings, PreferencesDialog, CustomThemeViewModel and visual CustomThemeDialog
│   ├── Launcher/                   Unified animated startup/launcher window (LauncherViewModel, LauncherWindow)
│   ├── Output/                     Log panel
│   └── Welcome/                    StartupWelcomeWindow (first-run developer note), WelcomeView (full start page) and EmptyWorkspaceView (shown when no tabs are open)
├── Licensing/                      LocalLicenseService, ServerLicenseService, UnverifiedLicenseService and Ed25519Token (shared with Updates)
├── Resources/Strings.resx          Every UI string (English)
├── Resources/Strings.es.resx       The same strings in Spanish (satellite assembly)
├── Shell/                          ShellViewModel, WorkspaceSessionStore, PendingWorkspaceTabViewModel/View, WindowProgressState, pane base classes, dialogs, pane templates
├── Updates/                        UpdateService and UpdateCoordinator verify signed website updates using FireStudio.update.pub. AppPackage disables this check for Store builds.
└── Theming/                        Colours, fonts and base styles (see architecture.md#theming)
    ├── design-tokens.json          The single source of the look: themes (seed colours, overrides) and shared sizes
    ├── Palettes/<Name>.xaml        One per theme (Linen, Merlot, and the collection themes), GENERATED from design-tokens.json; ThemeService swaps between them
    ├── Typography.xaml             Font families and the type scale (hand-written: pack-URI fonts)
    ├── Metrics.xaml                Radii, heights and spacing shared by control styles and views (generated)
    ├── Metrics.Compact.xaml        Compact density overrides (Control 28, GridRow 24, TreeItem 22, Tab 30, button padding 12, island inset 12,8)
    ├── AppThemes.cs, ThemePalettes.cs   What a theme is (dark or light), where its palette file is, which theme a palette is
    ├── ThemeSwatch.cs              A miniature window drawn from one theme's palette (the Preferences picker's tiles)
    ├── Motion.xaml, MotionTokens.cs, CubicBezierEase.cs   Motion durations and easing curves
    ├── MotionSettings.cs, MotionLevel.cs   The motion level (None, Low, Medium, High) and its tiers, capped by Windows' animation setting, live
    ├── MotionVisualStateManager.cs Visual state transitions that snap with reduced motion
    ├── Motion.cs                   Dialog entrance, popup entrance, tab cross-fade, pane fade-in, and result rise-in from code
    ├── Motion.Effects.cs           Press scale, hover lift, Appear, staggered item reveal, tree reveal, text change fade and smooth scrolling
    ├── ActivityLine.cs             2 px top-edge flame activity line and Activity.IsRunning adorner
    ├── DialogChrome.cs             Dialog title bar support: the close command, re-measure of self-sizing dialogs
    ├── RoundedClip.cs              RoundedClip.IsEnabled: clips a border's child to its rounded inner edge (panes)
    ├── Placeholder.cs              Placeholder.Text: hint text in empty inputs
    ├── StateLayer.cs               StateLayer: shared hover, active and drag opacity overlay for interactive templates
    ├── Controls/                   Control templates: Base (windows, dialogs, focus, text), StateLayer, Buttons, Inputs, Choices, Disclosure (Expander), SqlEditor, QueryBuilder, …
    ├── Theme.xaml                  Merges the dictionaries above (App.xaml adds the palette)
    ├── ThemeService.cs             IThemeService, AppTheme
    ├── CustomThemeColors.cs        Custom theme seeds, built-in starters, SQL syntax overrides and the WPF palette adapter
    ├── ColorWheel.cs               Interactive hue/saturation wheel and HSV/RGB conversion for the custom theme editor
    ├── WindowsThemeMonitor.cs      Follows Windows' AppsUseLightTheme preference live
    └── DockTheme.cs                AvalonDock theme fed by the palette
```

## src/FireStudio.DesignTokens

A console tool, not shipped; the app does not reference it and the app tests do. Run it with
`eng/generate-tokens.ps1`.

```
FireStudio.DesignTokens/
├── Program.cs                      CLI: writes the generated XAML; --check lists files that differ; --report shows contrast failures and derived-versus-used colours; --file tries another token file
├── XamlPaletteReader.cs            Reads committed palettes for tests
└── Generator.cs, XamlPaletteWriter.cs, XamlMetricsWriter.cs   Writes Palettes/<Name>.xaml and Metrics.xaml
```

## src/FireStudio.Palettes

```
FireStudio.Palettes/
├── TokenFile.cs                    Loads and validates design-tokens.json (themes, seeds, overrides, metrics)
├── PaletteLayout.cs                Every palette key in file order, with its kind and section comment
├── PaletteDeriver.cs               Seeds → the whole palette (the rules of docs/theme.md section 4)
├── ContrastRules.cs                The WCAG AA and distinctness rules every palette must meet
├── ColorMath.cs, Rgba.cs           sRGB, WCAG contrast, OKLab/OKLCH, mixing, finding the nearest shade that reaches a contrast
└── TokenValue.cs                   A palette in memory and its typed resource values
```

## tests

```
tests/
├── FireStudio.Core.Tests/
│   ├── main.cpp                    doctest entry point
│   ├── test_support.h              initialize_core(), TempDatabase (temp .fdb, deleted afterwards), FixtureCopy
│   ├── compatibility_tests.cpp     Firebird 3.0 and 4.0 databases from fixtures/, both engines side by side
│   └── *_tests.cpp                 One file per core area (connection, query, metadata, transaction, …)
├── fixtures/
│   ├── sample.sql                  Schema and data of the test databases
│   └── fb3-ods12.fdb, fb4-ods13.fdb  Made by eng/make-test-databases.ps1; tests open temp copies
└── FireStudio.App.Tests/
    ├── Support/Fakes.cs            FakeSession, FakeTransaction, FakeConnector, FakeDialogService, …
    ├── Support/Sta.cs              Runs a test body on an STA thread (views, resource dictionaries)
    ├── Support/WpfTracing.cs       Enables binding traces once at test-module initialization
    ├── Licensing/LocalLicenseServiceTests.cs  The trial starts on first launch, lasts 14 days, is remembered; keys get no fake validation
    ├── Updates/AppPackageTests.cs  A plain process is not packaged, so the update check stays on outside the Store
    ├── Localization/LocalizationTests.cs  Spanish has every key and placeholder of the English file, no empty text, no unused key, and the satellite assembly loads
    ├── Shell/AppIconTests.cs       The exe and every window carry the app icon, in every size Windows asks for
    ├── Theming/ThemeRulesTests.cs  No colour/font literals or nonzero view spacing literals, known resource keys, pill radii scoped to pill styles, theme styles and generated palettes
    ├── Theming/DesignTokensTests.cs  The committed XAML is what design-tokens.json generates; Merlot and Linen keep their colours (Fixtures/); enum, JSON, files and names agree
    ├── Theming/PaletteContrastTests.cs  Every palette meets the WCAG AA text and mark rules, the distinctness rules and the tone separation rules (each proven to catch its case)
    ├── Theming/WheelPassThroughTests.cs  A text box or list with nothing to scroll lets the mouse wheel through to the page around it
    ├── Theming/RoundedClipTests.cs   The clip follows the border's size, its inner radius, and turns off
    ├── Theming/PaneAssert.cs         What a pane and a pane splitter must look like, shared by the view tests
    ├── Theming/DialogChromeTests.cs  Every dialog draws a title bar in the palette, closes from it, follows a theme swap and shows all its content
    ├── Theming/TemplateMotionTests.cs  Templates show their first state at once, transition later changes, snap with reduced motion
    ├── Theming/MotionLevelTests.cs     Which tiers each level plays, scaled durations, and each effect's start, end state and gating
    ├── Features/Scripts/            Reader, analyzer, command, formatter, log export, runner and real-engine tests
    ├── Features/SqlEditor/          SqlScript, Run Script, Explain Plan, gutter/F8 navigation, view and database tests
    ├── Features/SavedQueries/       Store, classifier, codec, shared watcher, bundles, local state, VM/STA views, multi-DB runner, and FB3/FB5 starter tests
    ├── Features/Metadata/           DDL round trips, search, cancellation, preview and save tests
    ├── Features/SchemaCompare/      Schema comparer, sync script generator, view model, STA view, and real FB3/FB5 round-trip tests
    ├── Features/DatabaseDocumentation/   FB3/FB5 schema, view model, STA bindings, and WebView2 PDF export tests
    ├── Features/TableDataCompare/   Embedded FB3/FB5 row comparisons, view model, and STA view tests
    ├── Features/Monitoring/         Embedded snapshots, refresh lifecycle, STA views and isolated remote statistics and trace permissions
    ├── Snapshots/                   Snapshot.Render and one test per screen and state, rendered to PNG for design review (docs/snapshots.md)
    ├── Commands/, Connections/, Diagnostics/, Features/, Shell/   Mirrors src/FireStudio.App
    └── *DatabaseTests.cs           Go through the real bridge + embedded engine
```
