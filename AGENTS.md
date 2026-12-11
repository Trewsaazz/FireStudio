# Notes for AI coding agents

How to add a feature: [docs/adding-a-feature.md](docs/adding-a-feature.md). Project layout:
[docs/project-layout.md](docs/project-layout.md).

## Commits and pull requests

- Never add an AI as co-author: no `Co-Authored-By: Claude …` (or any other AI) trailer in commit
  messages, and no AI attribution line in pull request descriptions.
- Always when implementing a change make sure you work on a branch.
- Update Architecture file and project layout for documentation purposes.

## ONLY IF YOURE CLAUDE OPUS

- If you're in plan mode make your plans more detailed than they should be since most of the simple coding is done by sonnet and it benefits from the extra detail in your planning.

# Notes for AI Coding Agents

## Project documentation

Before implementing features, read and follow:

- How to add a feature: [docs/adding-a-feature.md](docs/adding-a-feature.md)
- Project layout: [docs/project-layout.md](docs/project-layout.md)
- Architecture: [docs/architecture.md]

These documents and the relevant feature specifications are the source of truth. Do not invent architecture, APIs, conventions or workflows.

## Git and collaboration

- Always work on a dedicated branch when implementing changes.
- Check `git status` and the current branch before modifying anything.
- Never discard, reset, clean, revert or delete existing work without explicit approval.
- Never commit an AI as co-author. Do not include `Co-Authored-By: Claude ...` or any other AI attribution in commit messages.
- Do not add AI attribution lines to pull request descriptions.
- Never commit, push, merge or rewrite Git history without explicit approval.

## Understanding the project

Before implementing a feature:

- Read all relevant documentation and design specifications.
- Inspect the existing implementation and tests.
- Read complete relevant classes and interfaces, not just isolated snippets.
- Search for existing methods, properties, commands and types before introducing new ones.
- Understand the dependencies and boundaries between FireStudio.App, FireStudio.Bridge and FireStudio.Core.
- Reuse established project patterns instead of creating parallel implementations.

## Working style: ponytail

- At the start of a session, activate the `ponytail` skill at its default `full` level and keep it on
  until the user says "stop ponytail" or "normal mode".
- Make the smallest complete change: reuse existing code, finish every caller, test and fixture the
  change touches, and name what was skipped or not checked at the end of the reply.

## Code knowledge graph (graphify)

- A local graph of this repo lives in `graphify-out/` (`graph.json`, `GRAPH_REPORT.md`, `graph.html`).
  It is gitignored and rebuilt locally, so it may not exist on a fresh clone.
- When `graphify-out/graph.json` exists, answer questions about the codebase from the graph before
  searching raw files:
  - `graphify def NAME`, `graphify callers NAME`, `graphify callees NAME`, `graphify tests NAME`,
    `graphify importers FILE`, `graphify outline FILE` for exact lookups.
  - `graphify query "<question>"`, `graphify path A B`, `graphify explain NAME` for broader ones.
- The graph is a snapshot of the tree when it was built. Treat it as a map and confirm against the
  source before editing. After substantial changes refresh it with `/graphify . --update`; build it
  from scratch with `/graphify .` if `graphify-out/` is missing. Inferred and ambiguous edges need
  verification.
- Do not commit `graphify-out/`.

## Planning

For substantial features or changes affecting multiple components:

1. Inspect the roadmap and the relevant design specification.
2. Identify affected projects, classes, interfaces, XAML, resources and tests.
3. Identify dependencies, architectural constraints, risks and edge cases.
4. Divide the implementation into small, independently verifiable phases.
5. Define concrete acceptance criteria for every phase.

Save implementation plans as Markdown in the repository root or in the documented planning location.

Do not begin substantial implementation before the plan has been reviewed and approved.

Small, isolated bug fixes do not require a separate formal plan.

## Implementation

- Implement one phase at a time.
- Make small, coherent changes instead of rewriting entire subsystems.
- Preserve existing APIs and architecture unless the specification explicitly requires changes.
- Reuse existing infrastructure, commands, interfaces and utilities.
- Avoid duplicated logic and copy-pasted implementations.
- Do not create duplicate classes, members, properties or commands.
- Do not introduce placeholder implementations, empty methods or fabricated functionality.
- Do not silently ignore method arguments or configuration options.
- Implement complete functionality, including UI wiring, event handling, error handling and state management where applicable.
- Do not modify unrelated functionality to make a feature appear complete.

## Build and verification

After each coherent implementation phase:

- Build the affected project.
- Run relevant tests.
- Fix errors before proceeding to the next phase.
- Check for regressions in existing functionality.

Before declaring a feature complete:

- Build the complete applicable solution.
- Run the relevant test suites.
- Verify that all acceptance criteria are satisfied.
- Inspect the final Git diff.

Pay particular attention to:

- C# async, cancellation, threading and resource disposal.
- Managed/native boundaries and C++/CLI compatibility.
- WPF XAML, bindings, commands, resources and event wiring.
- Database transactions, SQL execution and connection lifecycle.
- File encodings, streaming and error handling.
- Correct reporting of progress, results and execution timings.

FireStudio uses C++/CLI. A successful `dotnet build` of individual .NET projects does not necessarily verify the entire solution. Ensure the required Visual Studio MSBuild, MSVC toolchain and Windows SDK are available.

Never claim that something compiled or passed tests unless you actually ran the relevant command.

If a required compiler, dependency or environment is missing, report the limitation explicitly. Do not substitute assumptions for verification.

## Testing

- Add or update tests for new functionality.
- Test normal operation, error conditions and relevant edge cases.
- Use temporary databases for tests.
- Never run destructive operations against production or real user databases.
- Do not weaken, remove or bypass existing tests merely to obtain a passing result.
- Report tests that could not be executed.

## Independent review

Claude Opus is the preferred senior reviewer when available.

- Use Opus to independently inspect substantial implementations, their diffs and verification results.
- Opus may also implement corrections or take ownership of implementation when appropriate.
- Do not delegate code review to another small local model.
- Do not treat the implementation model's own approval as independent verification.

## Documentation

After implementing a feature:

- Review `docs/architecture.md` and `docs/project-layout.md`.
- Update both whenever the implementation changes the architecture, project responsibilities or project structure.
- Update the roadmap only when the corresponding acceptance criteria have actually been met.
- Keep documentation consistent with the code.
- Never document planned or incomplete functionality as implemented.

## Final report

At the end of an implementation, report:

1. What was implemented.
2. Which files and projects were changed.
3. Build results, including the commands executed.
4. Test results.
5. Acceptance criteria that were met or not met.
6. Remaining limitations and anything requiring manual verification.

Be precise. Never exaggerate completion.

## ONLY IF YOU ARE CLAUDE OPUS

When working in Plan mode, make plans more detailed than strictly necessary. Simpler implementation tasks are often delegated to Sonnet, which benefits from explicit steps, affected files, dependencies and acceptance criteria.
