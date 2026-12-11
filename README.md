<div align="center">

# FireStudio

### A modern, lightweight desktop client for Firebird SQL

*Work with your Firebird databases the way it should feel: fast, clear, and effortless, like a breeze.*

<br>

![Status](https://img.shields.io/badge/status-early%20development-orange?style=for-the-badge)
![License](https://img.shields.io/badge/license-PolyForm%20Noncommercial%201.0.0-blue?style=for-the-badge)
![Platform](https://img.shields.io/badge/platform-Windows-0078D6?style=for-the-badge&logo=windows&logoColor=white)
<br>
![C++](https://img.shields.io/badge/C++-00599C?style=for-the-badge&logo=cplusplus&logoColor=white)
![WPF](https://img.shields.io/badge/WPF-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![Firebird](https://img.shields.io/badge/Firebird%20SQL-F40F02?style=for-the-badge&logo=firebird&logoColor=white)

<br>

[About](#-about) •
[Why FireStudio](#-why-firestudio) •
[Goals](#-goals) •
[Tech Stack](#%EF%B8%8F-tech-stack) •
[Building](#-building) •
[Status](#-project-status) •
[Contributing](#-contributing) •
[License](#-license)

</div>

---

## 📖 About

**FireStudio** is a source-available desktop client for [Firebird SQL](https://firebirdsql.org/), free for non-commercial use.

Firebird is a powerful, mature, and reliable relational database that has quietly powered
countless businesses and applications for decades. Its tooling, however, hasn't always kept
pace with what developers and database administrators expect today. FireStudio aims to close that
gap with a clean, responsive, and approachable interface for everyday database work.

> [!NOTE]
> FireStudio exists for one reason: **to help people.** It's free for personal use, study, research
> and non-profits. No telemetry, just a useful tool, built in the open.

---

## 💡 Why FireStudio?

<table>
<tr>
<td width="50%" valign="top">

### ⚡ Fast by design
A native C++ core keeps things snappy, even when working with large databases and result sets.

</td>
<td width="50%" valign="top">

### 🎨 Modern and clean
A polished WPF interface that feels at home on today's desktops. No clutter, no dated dialogs.

</td>
</tr>
<tr>
<td width="50%" valign="top">

### 🧭 Approachable
Friendly to newcomers learning Firebird, while still giving experienced DBAs the depth they need.

</td>
<td width="50%" valign="top">

### 💚 Free for non-commercial use
Free for personal use, study, research and non-profits. Built by the community, for the community.

</td>
</tr>
</table>

---

## 🎯 Goals

FireStudio is at the very beginning of its journey. These are the core ideas guiding it. The
detailed plan lives in the [roadmap](docs/roadmap.md), and this section will grow as features land.

- 🔌 **Connections**: connect to Firebird servers, or open a local `.fdb` file directly with the built-in engine
- 🗂️ **Exploration**: browse databases, tables, views, procedures, and other objects at a glance
- ✍️ **Querying**: a comfortable SQL editor for writing and running queries
- 📊 **Results**: clear, fast presentation of query results
- 🛠️ **Administration**: everyday database tasks made simple

---

## 🛠️ Tech Stack

| Layer          | Technology                                              |
| -------------- | ------------------------------------------------------- |
| **Core**       | Native C++20: all database logic, no .NET dependencies  |
| **Bridge**     | C++/CLI: a thin managed wrapper around the core         |
| **UI**         | WPF on .NET 10                                          |
| **Database**   | Firebird SQL 3.0 and newer ([compatibility](#%EF%B8%8F-database-compatibility)) |
| **Build**      | Visual Studio 2026 / MSBuild, GitHub Actions CI         |

```
┌──────────────────┐     ┌──────────────────┐     ┌──────────────────┐
│  FireStudio.App  │ ──▶ │ FireStudio.Bridge│ ──▶ │  FireStudio.Core │ ──▶  Firebird
│   WPF · C#       │     │  C++/CLI         │     │   native C++20   │
└──────────────────┘     └──────────────────┘     └──────────────────┘
```

### 🗄️ Database compatibility

| Database made by | On-disk structure (ODS) | Local `.fdb` files (built-in engine) | Through a server |
| ---------------- | ----------------------- | ------------------------------------ | ---------------- |
| Firebird 5.0     | 13.1                    | ✅ Engine13 (Firebird 5.0.4)          | ✅ Firebird 3.0 or newer server that can open it |
| Firebird 4.0     | 13.0                    | ✅ Engine13 (Firebird 5.0.4)          | ✅ |
| Firebird 3.0     | 12.0                    | ✅ Engine12 (Firebird 3.0.14), bundled | ✅ |
| Firebird 2.5 and older | 11.x and older    | ❌ not supported                      | ❌ FireStudio needs a Firebird 3.0+ server |

- **Local files** open with the engines that ship inside FireStudio, so no Firebird installation is needed.
  Firebird 5's engine opens ODS 13.x. Only when it turns a file down because of its on-disk structure does
  FireStudio try the bundled Firebird 3.0 engine, which opens ODS 12.0 files.
- **FireStudio never upgrades or rewrites a database's ODS.** A Firebird 3.0 database stays a Firebird 3.0
  database and can still be opened by Firebird 3.0 afterwards.
- **New local databases** are created by the Firebird 5 engine, as ODS 13.1.
- **Through a server**, the server opens the file, so what it supports applies.

**Developer docs** (all listed in [docs/README.md](docs/README.md)): [architecture](docs/architecture.md) (layers, threading, errors, logging) ·
[project layout](docs/project-layout.md) (where everything lives) ·
[adding a feature](docs/adding-a-feature.md) (the layer-by-layer recipe)

---

## 🔨 Building

> [!IMPORTANT]
> WPF and C++/CLI are Windows-only, so FireStudio builds and runs on **Windows 10/11 (x64)**.

**Requirements**

- [Visual Studio 2026](https://visualstudio.microsoft.com/) with these workloads:
  - *Desktop development with C++*, plus the **C++/CLI support** component
  - *.NET desktop development*
- .NET 10 SDK (included with Visual Studio)

**Build**

Open `FireStudio.sln` in Visual Studio, select the `x64` platform, and press <kbd>F5</kbd>.

The first build downloads two official Firebird kits and checks their SHA-256:

- **Firebird 5.0.4** (about 25 MB) into `third_party/firebird/`. FireStudio uses its headers and ships its
  client library, `fbclient.dll`, and its embedded engine.
- **Firebird 3.0.14** (about 14 MB) into `third_party/firebird-engine12/`. FireStudio takes only its engine
  (`engine12.dll`, with ICU 52 and the Visual C++ 2010 runtime it needs), so local Firebird 3.0 databases open.

Or build from a *Developer PowerShell for VS 2026*:

```powershell
msbuild FireStudio.sln -restore -p:Configuration=Release -p:Platform=x64
```

**Run the tests**

```powershell
./eng/run-tests.ps1 -Configuration Release
```

| Suite | Framework | Covers |
| ----- | --------- | ------ |
| `tests/FireStudio.Core.Tests` | [doctest](https://github.com/doctest/doctest) | Native C++ core, including real databases through Firebird's embedded engines, and Firebird 3.0 and 4.0 databases from `tests/fixtures` |
| `tests/FireStudio.App.Tests` | [xUnit v3](https://xunit.net/) | View models and commands, plus the C++/CLI bridge end to end |

Network tests against a real server run when `FIRESTUDIO_TEST_SERVER` is set:
`./eng/start-test-server.ps1` starts one from the kit (CI always does this).

The xUnit suite also shows up in Visual Studio's Test Explorer. The doctest suite is a plain
executable (`x64\<Configuration>\FireStudio.Core.Tests.exe`), so set it as the startup project to debug it.

Every push is built and tested by [GitHub Actions](.github/workflows/build.yml), which uploads a
ready-to-run build as an artifact.

---

## 🚧 Project Status

> [!WARNING]
> FireStudio is in **early development** and is not ready for use yet. Things will change quickly,
> and nothing is stable.

Progress is tracked task by task in the [roadmap](docs/roadmap.md). Screenshots and usage guides
will be added here as the project takes shape.

---

## 🤝 Contributing

FireStudio is built to help people, and help building it is always welcome. Whether it's code,
ideas, bug reports, documentation, or simply sharing the project, every contribution counts.

Contribution guidelines are coming soon. In the meantime, feel free to open an issue to start
a conversation.

---

## 📄 License

FireStudio is licensed under the [PolyForm Noncommercial License 1.0.0](LICENSE).

- **Free for non-commercial use:** personal use, hobby projects, study, research, and use by
  non-profits, educational institutions and public bodies.
- **Commercial use requires a commercial license.** This includes internal use inside a
  company. To get one, [open an issue](https://github.com/Trewsaazz/FireStudio/issues) and
  we'll be in touch.

Versions released before this change remain under their original license.

---

<div align="center">

</div>
