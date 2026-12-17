# FireStudio

A fast Windows desktop client for Firebird SQL 3.0+.

Built with a native C++20 core, a thin C++/CLI bridge, and a WPF (.NET 10) UI. Local `.fdb` files open directly with bundled Firebird 5 and Firebird 3 engines — no server install required, and no silent ODS upgrades.

![Status](https://img.shields.io/badge/status-1.0-blue)
![License](https://img.shields.io/badge/license-PolyForm%20Noncommercial%201.0.0-blue)
![Platform](https://img.shields.io/badge/platform-Windows%20x64-0078D6)
![Stack](https://img.shields.io/badge/C%2B%2B20%20%7C%20C%2B%2B%2FCLI%20%7C%20WPF%20.NET%2010-512BD4)
![Firebird](https://img.shields.io/badge/Firebird-3.0%20--%205.0-F40F02)

## Install

FireStudio runs on Windows 10 and 11 (x64). Distribution includes a Microsoft Store package and an Inno Setup installer. Both include the Firebird embedded engines. The installer installs the .NET 10 Desktop Runtime if needed, and the Store package includes it. [FireStudio website](https://easystems.pro)

To run from a writable app folder in portable mode, create an empty file named `FireStudio.portable` beside `FireStudio.exe` before launch. The app creates `FireStudioData` there for settings, connections, sessions and logs. Saved passwords and license leases remain bound to the Windows profile or machine that issued them.

## What it does today

- **Connections:** Connect to Firebird servers or open local `.fdb` files directly. Multiple simultaneous connections, saved connections with Windows DPAPI password encryption, recent connections, and a `Production` flag that confirms before committing.
- **Explorer & metadata:** Object tree for tables, views, procedures, functions, packages, triggers, generators, domains, exceptions, roles, and indices. Dependencies viewer, database properties viewer, **Search in Metadata**, and full database or single-object DDL extraction with **Copy Object DDL**.
- **Data grid:** Browse, sort, filter, and edit rows inline with staged changes and commit/rollback. Keeps empty strings distinct from `NULL` (`Ctrl+0` sets `NULL`), and includes a BLOB viewer/editor (text, image, binary).
- **CSV export:** Save the committed rows matching a table grid's applied filter or the rows shown in a SQL result tab.
- **Object editors:** Visual editors with live DDL preview for tables (columns, PK, CHECK, UNIQUE, FK), views, indices (including expression indices), domains, generators, exceptions, stored procedures, and triggers.
- **SQL editor:** AvalonEdit-based editor with a custom Firebird lexer, syntax check as you type, autocomplete (including `NEW.`/`OLD.` trigger columns and package members), SQL formatter, explicit transaction control (`Read Committed` / `Snapshot` / `Snapshot Table Stability`), query cancellation, incremental result loading, CSV/TSV/`INSERT` copy, session restore, and query history.
- **Scripts:** Multi-statement script runner with `isql` command handling, transaction modes, on-error policies, `INPUT`, and streaming execution for large script files.
- **Visual query builder:** Drag tables in, wire joins from foreign keys or columns, configure criteria/grouping/sorting, and open the generated SQL.
- **PSQL debugger:** Step through stored procedures, functions, package routines, and triggers with breakpoints (conditional, hit count, logpoints), watches, context variables, time travel (`Step back`, `Re-run to here`, `Set value`), and DDL trigger / multi-trigger chain support.
- **Execution plan viewer:** `Query → Explain Plan` shows detailed and compact Firebird plans with full table scan, index operation, and full index scan counts.
- **Database comparison & design:** Compare schemas and generate sync scripts, compare rows by key, explore foreign keys in an ER diagram, and export a linked schema reference as HTML or PDF.
- **Administration & monitoring:** Manage users, roles and grants, back up and restore databases, and view active transactions, SQL statements, database statistics, index usage, and trace events.
- **UI & preferences:** Dockable panels, themes with automated contrast checks, English and Spanish, configurable shortcuts, and startup options for restoring sessions or reconnecting to selected databases.

See the [FireStudio 1.1 release notes](docs/release-notes-1.1.md) for merged changes and the [roadmap](docs/roadmap.md) for upcoming work.

[FireStudio logos and Microsoft Store assets](docs/branding.md)

## Database compatibility

| Database version | ODS | Local `.fdb` (bundled engine) | Through a server |
| --- | --- | --- | --- |
| Firebird 5.0 | 13.1 | Supported (`Engine13`, Firebird 5.0.4) | Supported |
| Firebird 4.0 | 13.0 | Supported (`Engine13`, Firebird 5.0.4) | Supported |
| Firebird 3.0 | 12.0 | Supported (`Engine12`, Firebird 3.0.14) | Supported |
| Firebird 2.5 and older | 11.x and older | Not supported | Not supported |

- Local files open with the bundled Firebird 5 engine first. Only if it rejects a file for its ODS does FireStudio fall back to the bundled Firebird 3.0 engine.
- **FireStudio never upgrades a database's ODS.** A Firebird 3.0 file stays ODS 12.0.
- New local databases are created by the Firebird 5 engine (ODS 13.1).
- For server connections, the server handles the file format.

## Architecture

```
FireStudio.App (WPF · C# · .NET 10)
        │
        ▼
FireStudio.Bridge (C++/CLI)
        │
        ▼
FireStudio.Core (native C++20, no .NET dependencies) ──▶ Firebird OO API
```

Developer docs are indexed in [docs/README.md](docs/README.md):
- [docs/architecture.md](docs/architecture.md) — layers, threading, errors, logging, theming
- [docs/project-layout.md](docs/project-layout.md) — where everything lives
- [docs/adding-a-feature.md](docs/adding-a-feature.md) — layer-by-layer checklist for new features
- [docs/roadmap.md](docs/roadmap.md) — completed work and what's next

## Building

WPF and C++/CLI are Windows-only, so FireStudio builds and runs on **Windows 10/11 (x64)**.

**Requirements**

- Visual Studio 2026 with:
  - *Desktop development with C++* + **C++/CLI support**
  - *.NET desktop development*
- .NET 10 SDK (included with Visual Studio)

**Build**

Open `FireStudio.sln` in Visual Studio, select `x64`, and press `F5`, or build from PowerShell:

```powershell
.\eng\build.cmd Release x64
```

The first build downloads and SHA-256-verifies two official Firebird kits:
- **Firebird 5.0.4** (~25 MB) into `third_party/firebird/` (`fbclient.dll`, headers, and `Engine13`).
- **Firebird 3.0.14** (~14 MB) into `third_party/firebird-engine12/` (`engine12.dll`, ICU 52, and the VC++ 2010 runtime).

**Tests**

```powershell
./eng/run-tests.ps1 -Configuration Release
```

| Suite | Framework | Covers |
| --- | --- | --- |
| `tests/FireStudio.Core.Tests` | doctest | Native C++ core against embedded Firebird 3 & 5 engines and fixtures in `tests/fixtures` |
| `tests/FireStudio.App.Tests` | xUnit v3 | View models, commands, UI/theme rules, and the C++/CLI bridge end to end |

To include remote core tests, set `FIRESTUDIO_TEST_SERVER` and `FIRESTUDIO_TEST_PASSWORD` for a disposable local Firebird instance, or run `./eng/start-test-server.ps1`. Set `FIRESTUDIO_TEST_PORT` when the test instance uses a port other than 3050. GitHub Actions runs the build and tests on pushes and pull requests. [.github/workflows/build.yml](.github/workflows/build.yml)

## Licensing

Every installation includes a **14-day free trial** starting from first launch.

After the trial, FireStudio is licensed under the [PolyForm Noncommercial License 1.0.0](LICENSE):
- **Free for non-commercial use** (personal use, hobby projects, study, research, non-profits, education, and public bodies) — request a free license.
- **Paid for commercial use** (including internal use inside a company) — requires a commercial license.

To request a free non-commercial license or buy a commercial license, visit [easystems.pro](https://easystems.pro).

## Contributing

Issues, bug reports, and pull requests are welcome. Open an issue before starting large changes so we can agree on scope.
