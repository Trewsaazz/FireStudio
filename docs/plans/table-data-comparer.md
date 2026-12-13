# Table Data Comparer

## Scope

Complete the [Phase 3 roadmap item](../roadmap.md#phase-3--schema--metadata-tools). The comparer
is a read-only document for two persistent user tables in one or two open databases. Open it from
**File > Compare Table Data** or from a table in Explorer, where the selected table is prefilled on the left.
Choose a database and table on each side. The results show counts for **Left only**, **Right only**,
**Changed**, and **Equal**. Select a difference to see the key and both values for each compared
column, with a marker on changed cells. The first release stops at inspection.

Match columns by their exact Firebird identifier, independently of column order. Default to the
shared primary-key columns, including composite keys. Allow choosing other shared, comparable
columns as the match key. If a custom key contains NULL or duplicates on either side, report the
side and let the user choose a different key. Keys and values use ordinal text equality and
typed comparisons. Show columns omitted because they appear on one side, have incompatible
types, or use an unsupported type. The initial comparison excludes BLOBs, arrays, and computed
columns. A comparison with omitted columns describes equality only for the columns it checked.

## Phase 1 — Comparison and database reads

- Add the comparison logic in `FireStudio.App/Features/TableDataCompare`. Reuse
  `IDatabaseSession.ListObjectsAsync`, `DescribeTableAsync`, `TableQuery.Quote`, and the existing
  query cursor. Project only compared columns. Validate the cursor's metadata against the
  proposed comparison before treating a value as comparable. Compare binary values by contents,
  keep NULL and empty strings distinct, and preserve the precision of Firebird exact numerics
  that exceed .NET decimal precision. Use a lossless SQL projection where the bridge's normal
  numeric conversion can round. Report unsupported values explicitly.
- Add a read-only snapshot entry point to `IDatabaseSession`, `FirebirdConnector`, and
  `FakeSession`, using the existing Bridge `BeginTransaction` read-only flag. Use a dedicated
  attachment per distinct selected session with one snapshot for both tables on the same
  connection. Two separate databases each get their own snapshot. Dispose cursors, transactions,
  and attachments when a scan finishes, fails, or is cancelled.
- Fetch rows in batches and match them by typed keys. Limit each side to 100,000 rows and use a
  128 MiB estimated scan budget. If a comparison exceeds a limit, show an explicit error and
  discard the incomplete result. Keep the scan and matching work off the UI thread.
- **Acceptance:** Tests cover equal, changed, and one-sided rows, empty tables, composite keys,
  missing and incompatible columns, quoted identifiers, NULL versus empty text, binary values,
  exact numerics, duplicate/NULL custom keys, cancellation, and limit handling. Integration tests
  use temporary embedded Firebird 3 and 5 databases and exercise same-connection and cross-database
  reads, including isolation from uncommitted changes. Build before proceeding to Phase 2.

## Phase 2 — Document and entry points

- Add `TableDataCompareViewModel` and `TableDataCompareView`, following the schema comparer for
  document lifetime and connection updates. Use the existing value formatter and themed grid.
  Provide keyboard-accessible selectors, Compare and Cancel commands, a difference grid, and a
  selected-row detail grid. Show status and errors inline. Invalidate results when the inputs
  change and cancel active work when the document closes or a selected connection disconnects.
- Wire `MainWindow.xaml`, `ShellViewModel`, `PaneTemplates.xaml`, and the Explorer table context
  menu and command. Add localized strings in `Strings.resx` and reuse the compare icon.
- **Acceptance:** Shell and Explorer tests cover both launch paths and the prefilled table.
  View-model tests cover selections, results, errors, cancellation, and disconnects. An STA view
  test checks bindings and displays a selected row's values. A manual walkthrough covers first
  launch, both comparison modes, keyboard navigation, and readability in Merlot and Linen.

## Phase 3 — Verification and documentation

Run `eng\build.cmd Debug` and `eng\run-tests.ps1 -Configuration Debug`, inspect the final diff,
and refresh the code graph. Update architecture and project layout to reflect the new feature.
Tick off the roadmap item once the acceptance checks are met.
