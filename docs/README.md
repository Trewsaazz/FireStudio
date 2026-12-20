# FireStudio docs

Every project document lives in this folder. Read this page first, then only what the task needs.
Rules for AI agents are in [AGENTS.md](../AGENTS.md); building and running the tests are in the
[README](../README.md#-building).

## The code graph

A local knowledge graph of the repo lives in `graphify-out/` (`graph.json`, `GRAPH_REPORT.md`).
**Use it whenever you can, before searching or reading raw files.** It answers "where is X" in one call
instead of a dozen greps. It is gitignored, so it may be missing on a fresh clone: build it with
`/graphify .`.

| Need | Command |
| ---- | ------- |
| Where a type, method or function is defined | `graphify def NAME` |
| The symbols in a file, with line numbers | `graphify outline FILE` |
| A node and what it connects to | `graphify explain NAME` (if ambiguous, use the `FILE::Symbol()` form it suggests) |
| The code around an idea | `graphify query "<question>"` |
| The architectural hubs | `graphify god-nodes`, or read `graphify-out/GRAPH_REPORT.md` |

- This graph records definitions and structure, not calls: `callers`, `callees`, `tests`, `importers`
  and `path` come back empty here. For who calls or tests something, grep for the name.
- The graph is a snapshot from when it was built. Confirm against the source before editing.
- After substantial changes, refresh it with `/graphify . --update`.
- Never commit `graphify-out/`.

## Which doc answers what

| Doc | Read it when you need |
| --- | --------------------- |
| [architecture.md](architecture.md) | How the three layers (Core C++20 → Bridge C++/CLI → App WPF) work together; startup, shell, commands, connections, scripts, licensing, theming; threading, errors, logging; the build and the tests |
| [project-layout.md](project-layout.md) | Where a folder or file lives and what it holds |
| [adding-a-feature.md](adding-a-feature.md) | The step-by-step recipe for a new feature, layer by layer |
| [theme.md](theme.md) | The design specification: brand, themes, palette rules, type, shape, icons, components, motion. Code comments cite it as "docs/theme.md, section N" |
| [theme-collection.md](theme-collection.md) | The draft behind the fifteen collection themes (implemented; `design-tokens.json` holds the real values) |
| [theme-collection-accessible.md](theme-collection-accessible.md) | The ten accessible themes (implemented; `design-tokens.json` holds the real values) |
| [redesign-roadmap.md](redesign-roadmap.md) | The Weightless redesign and the Phoenix theme: audit, motion map, design system brief and the ordered design tasks (D0 to D7) |
| [snapshots.md](snapshots.md) | How to render screens to PNG to review the design, and how to add a screen |
| [roadmap.md](roadmap.md) | What is done, what is next, and the order of work |
| [release-notes-1.1.md](release-notes-1.1.md) | User-facing changes merged for FireStudio 1.1 |
| [release-notes-1.2.md](release-notes-1.2.md) | User-facing changes for FireStudio 1.2 |
| [branding.md](branding.md) | FireStudio logo files for the app, installers, website and Microsoft Store |
| [known-bugs.md](known-bugs.md) | Runtime bugs found while testing. Code comments cite them as "known-bugs #N" |
| [plans/execution-plan-viewer.md](plans/execution-plan-viewer.md) | Implementation plan for debugger bug #12 and the estimated execution plan viewer |
| [plans/design-spacing.md](plans/design-spacing.md) | Implementation plan for design roadmap D0.2 and D0.3 |
| [plans/weightless-redesign.md](plans/weightless-redesign.md) | Phase gates and dependencies for the remaining Weightless and Phoenix redesign |
| [plans/monitoring-performance.md](plans/monitoring-performance.md) | Phase 5 implementation plan, starting with the active transaction monitor |
| [plans/saved-queries-library.md](plans/saved-queries-library.md) | Four-phase implementation plan for the Saved & Shared Queries Library |

## Quick jumps

| Question | Section |
| -------- | ------- |
| What runs on which thread? | [architecture.md#threading](architecture.md#threading) |
| How are errors raised and shown? | [architecture.md#errors](architecture.md#errors) |
| How does logging work? | [architecture.md#logging](architecture.md#logging) |
| How do scripts and script files run? | [architecture.md#scripts](architecture.md#scripts) |
| How are colours, fonts and themes wired? | [architecture.md#theming](architecture.md#theming) |
| How are palettes derived and checked? | [theme.md#4-palettes](theme.md#4-palettes) |
| Which tests exist and how do they run? | [architecture.md#testing](architecture.md#testing) |
| What should I work on next? | [roadmap.md#where-things-stand](roadmap.md#where-things-stand) |
| How do I create an ER diagram or change a relationship? | [architecture.md#database-designer](architecture.md#database-designer) |
| Where do I manage accounts, permissions, backups and Firebird instances? | [architecture.md#administration](architecture.md#administration) |
| How do I inspect open transactions? | [architecture.md#active-transactions](architecture.md#active-transactions) |

## Other notes in the repo

- `third_party/*/README.md`: where each vendored asset (fonts, Lucide icons, AvalonDock templates)
  comes from, its licence, and how to update it.
- `.github/workflows/build.yml`: the CI build.
