# Phase 5 — Monitoring & Performance

Ship each part through its normal entry point and verify it before moving to the next. All six parts are implemented (the open verification items, mostly on real servers, are listed under each item in the [roadmap](../roadmap.md#phase-5--monitoring--performance)).

## 1. Active transaction monitor

- Add **Active Transactions** to the Tools menu alongside the other database tools and to the Explorer menu for a connected database. Use the existing command registry and the database designer's per-connection document pattern in `ShellViewModel`. Register the WPF view in `PaneTemplates.xaml`, put labels and errors in `Strings.resx`, and use the themed grid and activity line.
- In `Features/Monitoring`, read `MON$TRANSACTIONS` and `MON$ATTACHMENTS` through `IDatabaseSession.OpenAnotherAsync` and `BeginReadOnlySnapshotAsync`. Give the document its own attachment and end each snapshot before the next refresh. Exclude the monitor's own attachment with `CURRENT_CONNECTION`. Show open transactions in both idle and active states, oldest first by default, with transaction and attachment IDs, user, state, start time, age, isolation and read-only status. Calculate age on the server to avoid differences between the server and client clocks. Verify timestamp and isolation handling on Firebird 3 and 5.
- Refresh on open and on demand. Offer five-second automatic refresh as an opt-in while the tab is selected. Allow one read at a time, retain the last successful snapshot on error, and show its timestamp alongside any refresh failure. Cancel work when the tab closes or its database disconnects, dispose the attachment after in-flight work ends, and discard results that arrive after close. Explain in the view that results reflect the current login's Firebird visibility. Keep transaction inspection read-only.
- **Acceptance.** One tab opens per connection and closes on disconnect. In temporary Firebird 3 and 5 databases, open a transaction on a second attachment, verify its ID and metadata, finish it and verify that the next refresh removes it while the monitor stays out of the results. On an isolated server, verify a regular account's scoped view with a second account and compare it with an administrator's view. Test refresh overlap, cancellation, retry after error, and late completion with the session fakes. Verify shell command routing, WPF bindings, keyboard access and themed busy, empty and error states.

Firebird holds monitoring data fixed until the transaction ends. The same read-only snapshot can support several related queries in a later part. [Firebird 3 monitoring tables](https://www.firebirdsql.org/file/documentation/chunk/en/refdocs/fblangref30/fblangref30-appx05-montables.html) · [Firebird 5 monitoring tables](https://www.firebirdsql.org/file/documentation/chunk/en/refdocs/fblangref50/fblangref50-appx05-montables.html)

## 2. Live SQL monitor

Implemented as `SqlMonitorViewModel` on the shared `MonitorViewModel`. Showing query events between snapshots is left for the trace viewer (part 6).

- Reuse the monitoring document's attachment and refresh lifecycle for `MON$STATEMENTS`. Show running statements and stalled cursors with their attachment, transaction and SQL text. Display Firebird's sample time and keep statement text in the document. Use part 6's trace stream for query events between snapshots.
- **Acceptance.** On Firebird 3 and 5, observe a running statement or open cursor from a second attachment, inspect its SQL text and verify that its status updates after execution or cursor close. Verify empty and permission-scoped results and ensure shared polling stays bounded to one in-flight capture per document.

## 3. Database statistics

- Use `MON$DATABASE` and the monitoring statistics tables for page counts, transaction horizons, I/O and record counters. Build an on-demand physical report for page fill, fragmentation and record versions through the existing `FirebirdMaintenance` utility infrastructure. Verify the supported `gstat` or Services Manager path for embedded and remote targets before wiring it up. Show which counters are cumulative and when each report was collected.
- **Acceptance.** Read logical counters and the physical report from temporary Firebird 3 and 5 databases with known tables and updated rows. Check a remote report on an isolated server and exercise cancellation, unsupported targets and denied access. [Firebird gstat reference](https://firebirdsql.org/file/documentation/html/en/firebirddocs/gstat/firebird-gstat.html)

## 4. Index statistics and usage

- Start with a per-table index list in the monitoring document using existing index metadata (`DescribeIndexAsync`), extending the App query only for values it does not expose. Add a user-initiated recompute action using `SET STATISTICS INDEX`, the project's `Ddl.Quote` for identifiers, and the existing explicit database-transaction pattern. Refresh selectivity after commit and surface Firebird's permission errors inline.
- Then add usage analysis using the existing Explain Plan path (`GetExecutionPlanAsync`) for selected SQL and statement plans where supported. Show the index metadata and evidence from the displayed query or capture window. Leave indexes without observations marked as having no usage observed.
- **Acceptance.** On Firebird 3 and 5, recompute a quoted index against controlled test data and read the value back after commit. Verify failure and retry. Show index use for a query with a known index plan and table scan for a query with a known natural plan. Ensure a missing or unrecognized plan leaves usage unknown.

## 5. Procedure, trigger and view analyzer

- Reuse Explorer's dependency queries, object descriptions and the existing PSQL parser where applicable. Start with findings that can point to evidence: inactive triggers, invalid compiled objects where Firebird exposes that flag, and objects with no known inbound dependencies. Show the supporting object or source and provide a route back to its editor. Add observed use once trace data is available. Label metadata and capture coverage so callers through dynamic SQL or external clients remain possible.
- **Acceptance.** In temporary Firebird 3 and 5 databases, test each supported object type with and without a known dependent object, including a routine called externally or through dynamic SQL. Verify that every reported finding links to evidence, and that unknown coverage stays visible.

## 6. Trace and audit viewer

- Verify Firebird 3 and 5 Services Manager trace start, streaming and stop on isolated servers. Reuse the maintenance service infrastructure where it supports those operations. Use a cancellable service stream, with a Core/Bridge change if the existing utility runner cannot control and clean up streams reliably. Add a database-scoped viewer with start and stop, a bounded event list, filters and raw event text for entries the parser cannot interpret. Offer the live SQL view a feed of statement events from the same capture. Run a permission check against Firebird's user-trace and system-trace rules before deciding which audit sources the viewer can open. Privately configured audit files require a separately verified retrieval path.
- **Acceptance.** On isolated Firebird 3 and 5 servers, capture a known short query between monitor samples, distinguish start and finish events, exercise limited permissions, and verify that stop, cancellation, disconnect and window close release the trace session. Check high-volume and unrecognized records and verify that trace contents stay out of application logs. [Firebird trace configuration](https://www.firebirdsql.org/docs/chunk/en/refdocs/fbconf/fbconf-trace.html)

## Verification

After each part, run `eng\build.cmd Debug` and the affected tests with `eng\run-tests.ps1`. Run the full build and test suites before marking the relevant roadmap items complete. Review the final diff, update the architecture and project layout docs for any new responsibilities, and refresh the code graph. Record any server or manual UI verification that remains open.
