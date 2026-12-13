# HTML/PDF database documentation generator

## Scope

Complete the [Phase 3 roadmap item](../roadmap.md#phase-3--schema--metadata-tools). Open **Generate
Database Documentation** from the File menu or an open database's Explorer menu. The document
shows a preview and offers **Save HTML**, **Save PDF**, and **Refresh**.

The report covers the user schema and database identity using the display name, Firebird version,
ODS, and SQL dialect. A linked contents list leads to tables, views, procedures, functions,
packages, triggers, domains, sequences, exceptions, roles, and standalone indexes. Tables show
column types, nullability, defaults, comments, and constraints, with links to referenced tables.
Other object sections show comments and available definition SQL. The generator reads the
user-schema catalog and the engine details. The display name is the only connection label
included in the report.

## Phase 1 — Schema report and HTML

- Add the report builder in `FireStudio.App/Features/DatabaseDocumentation`. Reuse
  `DatabaseSchemaLoader`, `DatabaseSchemaSnapshot`, and `SchemaObjectDdl`. Load through a dedicated
  attachment using `IDatabaseSession.OpenAnotherAsync` and pass cancellation through the existing
  metadata calls. Dispose the attachment after loading. The existing App, Bridge, and Core session
  interfaces cover the report.
- Render a self-contained UTF-8 HTML document with a contents list, stable internal anchors,
  repeatable section order, semantic tables, and print styles. Encode every database-supplied
  name, comment, and SQL definition as text. Use generated anchors and local CSS so the report
  works from disk. Keep report headings and labels in `Strings.resx`.
- **Acceptance:** Renderer tests cover an empty schema, all object sections, composite keys,
  foreign-key links, quoted identifiers, Unicode, multi-line descriptions, and markup characters.
  Integration tests on temporary embedded Firebird 3 and 5 databases verify representative
  definitions, comments, and links through the normal metadata APIs. Build and run these tests
  before adding the preview.

## Phase 2 — Preview and export

- Add `DatabaseDocumentationViewModel` and `DatabaseDocumentationView` as one document per open
  database. Use `IDatabaseDocument`, `PaneTemplates.xaml`, `ShellViewModel`, the command registry,
  and Explorer's database menu. Show loading progress and inline errors. Cancel database reads
  and discard late results when the document closes, refreshes, or disconnects.
- Use the same HTML for the preview and PDF. Host WebView2 in the document and navigate to a
  private temporary HTML file. Initialize the control lazily on the WPF dispatcher, disable script
  and external navigation, and wait for the intended page to finish loading before calling
  `PrintToPdfAsync`. Use the Evergreen runtime and keep HTML export available if it is missing.
  [Local content](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/working-with-local-content),
  [PDF export](https://learn.microsoft.com/en-us/microsoft-edge/webview2/how-to/print?tabs=dotnetcsharp),
  [runtime distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution).
- Use `IDialogService.PickFileToSave` for both formats. Write to a temporary file alongside the
  destination, and replace the destination only after a successful write. Prevent overlapping
  exports. On cancellation, disconnect, or PDF failure, discard the temporary output and preserve
  the destination. Dispose the preview and clean up its temporary files when the document closes.
- **Acceptance:** Shell and STA view tests cover both launch paths and the command bindings.
  Tests cover loading, refresh, successful HTML export, a missing PDF runtime, write errors,
  cancellation, and cleanup. Export a real PDF from a multi-page fixture and inspect rendered
  pages for readable Unicode, complete tables and SQL, and page breaks without clipping.

## Phase 3 — Verification and documentation

Run `eng\build.cmd Debug`, `eng\run-tests.ps1 -Configuration Debug`, and `git diff --check`.
Open the HTML offline and verify its links. Walk through preview, refresh, and both export paths.
Update architecture and project layout, refresh the code graph, and tick the roadmap item after
the acceptance checks pass.
