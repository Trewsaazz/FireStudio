# Weightless and Phoenix implementation

Implement the approved [design roadmap](../redesign-roadmap.md#4-ordered-tasks) in order. The roadmap
owns design values, per-task checklists and snapshot criteria. Use the existing spacing work as the
baseline and carry the uncommitted changes forward on dedicated design branches.

| Phase | Implementation | Acceptance |
| --- | --- | --- |
| D0 | Finish the shared disclosure template, debugger and table compare headers, and gallery. | Open and closed states render in Merlot and Linen. The chevron rotates in both directions and snaps with reduced motion. Content follows `IsExpanded` immediately. |
| D1 | Update `theme.md`, extend the existing palette generator and theme picker with Phoenix, bundle static Google Sans Flex fonts, then wire the scale and font choices through Preferences and `AppearanceSettings`. | Exact Phoenix overrides and accessible generated palettes. Font resources resolve, tabular digits align, and preferences apply to open views and reload from storage. Existing theme settings still load. |
| D2 | Update the shared XAML dictionaries and their rule tests for island spacing, state layers, buttons, inputs, grids, popups and tabs. | Gallery and affected views meet the phase's design and interaction rules in all three reference themes. Existing WPF bindings, keyboard behavior and live palette swaps remain covered. |
| D3 | Rebuild the table data compare setup, result filters and details through its existing view model. | Compare, swap, cancel and filter tests pass. Before, running and result states render in Phoenix, Merlot and Linen. Record these as reference captures. |
| D4 | Update the shared motion tokens and wire the activity line to operations' existing running state. Add remaining transitions through the current reduced-motion settings. | Activity starts and completes correctly, reduced motion uses static states, and no data animates. Busy work retains its accessible progress text. |
| D5 | Update `MainWindow`, add the startup launcher and empty workspace, and wire startup choices through existing settings and connection commands. | Keyboard-only start, cancel and recent-connection flows work. Startup honors a passed file and saved preferences. Dark and light shell captures cover the launcher and empty workspace. |
| D6 | Apply compact metric overrides through appearance settings and implement focus mode through the existing docking shell. | Comfortable and Compact snapshots fit. Focus mode restores exactly the panes that were visible when entered. |
| D7 | Review remaining screens against the pilot, verify focus, tooltips and automation names, then change the default for new installs. | All screen checks pass. Saved themes load unchanged. A new install uses Phoenix and passes the accessibility checks. |

D1 keeps the current default until D7. D3 uses the compare operation's current busy state until the
shared activity line arrives in D4. D2 supplies popup styling and the transitions specified there;
D4 verifies them alongside the remaining transitions. Core and Bridge remain covered by the full
solution build and test suites. Database behavior stays with the existing services and fake sessions.

The D1 visual review identified two contrast checks to carry forward. Verify the Connect dialog's
production and password checkboxes in dark themes when updating controls in D2. Check the selected
SQL text foreground in Linen during the D7 screen pass. Both were visible in the before captures.

For D2, verify the shell radius and splitter metrics before changing control templates. Give reused
state layers their own template so the shared motion and reduced-motion behavior has one testable
implementation. Keep selection fills and focus indicators in the host controls. Apply the shared
state layer first, then the button, input, grid and popup designs in roadmap order. Cover keyboard
and validation states as well as hover and pressed states in the gallery and STA tests.

At each phase boundary run `eng/build.cmd Debug` and `./eng/run-tests.ps1 -Configuration Debug`.
Run the relevant tests between tasks and `./eng/generate-tokens.ps1 -Check` for palette and metric
changes. Capture before and after images in separate directories, compare them, and obtain the
roadmap's independent review of the after images. Update completed checkboxes after verification.
Review the diff, update the architecture and project layout docs when responsibilities change,
and refresh the gitignored local code graph with `graphify update .`.
