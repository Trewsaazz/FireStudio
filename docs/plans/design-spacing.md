# Design roadmap D0.2 and D0.3

[D0.2 and D0.3](../redesign-roadmap.md#phase-d0-foundations-that-do-not-depend-on-the-look)
share the same spacing inventory. D0.2 defines the resources and D0.3 adopts them across the app.
Work on `design/d0-2-d0-3-spacing` and verify each phase before starting the next.

## D0.2 Spacing tokens

- Record the distinct view `Margin` and `Padding` values and map each to a shared `Thickness`.
  The current inventory has 575 assignments in 34 XAML files, including 12 literal zeros and three
  negative margins. Normalize WPF's one-, two- and four-value forms before deduplicating. Snap each
  edge to the nearest multiple of four, with ties away from zero and signs preserved. Check the
  welcome glow, welcome shortcut panel and object editor tab margin when reviewing those offsets.
- Update [theme.md section 6](../theme.md#6-shape-and-space) first. Add `Space.1`, `.2`, `.3`, `.4`,
  `.6` and `.8`, the specified `Inset.Island` and `Inset.Dialog`, and the `Gap.*` and inset variants
  needed by the inventory. Reuse an existing resource where it has the same purpose. Generate
  `Metrics.xaml` from `design-tokens.json` using the current `Double` and `Thickness` support. Update
  the generated header to describe view spacing and update the metrics entries in the architecture
  and project layout docs.
- Accept when `./eng/generate-tokens.ps1 -Check` and `DesignTokensTests` pass, all original metric
  keys still have their original values, and the generated dictionaries load in the app. Extend
  the fixture assertion to verify every original key while allowing new keys. Confirm the baseline
  snapshots are unchanged at this phase.

## D0.3 Adopt the tokens in views

- Migrate all affected XAML under `Features/` and `Shell/`, plus `MainWindow.xaml`. Use dynamic
  references from view attributes and setters, retaining literal zero. Preserve existing layout
  structure and behavior. Check for any snapping that causes clipping or overflow at supported
  window sizes, especially in forms and narrow toolbars.
- Extend `ThemeRulesTests` to reject nonzero literal `Margin` and `Padding` in the scoped files,
  including roots, setters and property elements. Failures report the file and line. Verify the
  rule rejects a representative nonzero value and accepts resource references and zero.
- Accept when the guard passes across the full scope and the Merlot and Linen before/after captures
  show only the intended spacing changes. Check dialog content and shell separately where the
  snapshot harness does not capture them. Have a second agent review the after images against the
  redesign brief.

## Verification and closeout

Build with `eng/build.cmd Debug` and run the affected tests at each phase. Run
`./eng/run-tests.ps1 -Configuration Debug` at the end and keep the before and after snapshot sets in
separate directories under `artifacts/snapshots/`. After verification, update the D0.2 and D0.3
checkboxes, check the diff, and refresh the local graph with `graphify update .`. When commits are
approved, verify the report against the resulting branch HEAD. Keep `graphify-out/` ignored.
