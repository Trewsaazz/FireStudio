# FireStudio design roadmap: Weightless and Phoenix

This document is the redesign plan for FireStudio's interface. It has four parts: an audit of the
interface as it is in the code today (section 1), where motion helps and where it must not be used
(section 2), the design system brief every agent works from (section 3), and the ordered tasks
(section 4). The feature roadmap stays in [roadmap.md](roadmap.md); this plan runs beside it, and its
tasks are interleaved with features.

Source of truth. [theme.md](theme.md) remains the design specification. A task in this plan that
changes a rule first changes theme.md, then the code, exactly as theme.md asks. Where this plan and
theme.md disagree before that update, this plan describes the intended new rule.

Platform. FireStudio is WPF on .NET 10. Every specification below is expressed in WPF terms: resource
keys in `Theming/`, `DynamicResource`, control templates, `VisualStateManager`, `CubicBezierEase`. There
is no CSS, no `prefers-reduced-motion` (FireStudio uses `MotionSettings`), no letter-spacing (WPF has
no tracking property for `TextBlock`) and no spring physics engine.

## 0. Direction in one paragraph

Weightless takes the calm of Google's Antigravity and Gemini products and applies it to a database
tool. The interface rests in near-monochrome: surfaces are separated by tone rather than lines, corners
are generous, primary actions are pills, and type is Google Sans Flex. Colour is earned: it marks
selection and focus, and when work is running a thin flame-coloured light travels along the edge of the
island doing that work. Data is never decorated and never animated. The flagship theme is Phoenix, a
hand-tuned dark theme; the other themes stay, carry the same structure, and are generated as before.

## 1. Audit of the current interface

Measured in the code on 2026-12-14 (`src/FireStudio.App`).

### 1.1 Inventory

Windows. `MainWindow` plus 11 dialogs (`ConnectDialog`, `BlobEditorDialog`, `PreferencesDialog`,
`ChoiceDialog`, `MetadataDialog`, `MetadataSearchDialog`, `ExecutionPlanDialog`, `BreakpointDialog`,
`DebugLaunchDialog`, `GeneratedSqlDialog`, `SetValueDialog`). All draw their own title bar
(`Window.Base`, `Window.Dialog`); `DialogChromeTests` enforces it. The native Windows title bar seen in
the table data walkthrough comes from a development harness outside the repository.

Views and documents (33 XAML files in `Features/` and `Shell/`). Explorer, SQL editor, table data,
table data compare, schema compare, query builder, object editor with eight forms (table, view,
procedure, trigger, domain, index, generator, exception), dependencies, query history, output,
database properties, database documentation, debugger and PSQL source, welcome page, pane templates.

Shell. Custom 40 px title bar with logo, integrated menu and the active connection chip; 44 px
activity bar with panel toggles and the Preferences gear; AvalonDock islands on the canvas, 6 px from
the window edge (`Theming/Docking.xaml`); 24 px status bar.

Styles in `Theming/Controls/`:

| File | Keyed styles |
| --- | --- |
| Base.xaml | `Window.Base`, `Window.Dialog`, `WindowChrome.Dialog`, `WindowChrome.DialogResizable`, `Focus.Ring`, `Border.Pane`, `GridSplitter.Pane`, `Label.Form`, `Text.Display`, `Text.Title`, `Text.Subtitle`, `Text.Lead`, `Text.Muted`, `Text.Caption`, `Text.Error`, `Text.Warning` |
| Buttons.xaml | `Button.Primary`, `Button.PrimaryLarge`, `Button.SecondaryLarge`, `Button.Ghost`, `Button.Icon`, `Button.Danger`, `Button.DangerFilled`, `Button.Card`, `Button.Link` |
| Choices.xaml | `CheckBox.Toggle`, `ToggleButton.LogFilter`, implicit CheckBox and RadioButton |
| Inputs.xaml | `InputBase`, `TextBox.Code`, `TextBox.Value`, `TextBox.CodeInPane`, ComboBox |
| DataGrid.xaml | `DataGrid.SelectAllButton`, `DataGrid.HeaderGripper`, `Border.ValueChip`, `TextBox.Cell`, implicit grid styles |
| Menus.xaml | `Overlay.Panel`, `MenuItem.TopLevel`, `MenuItem.Submenu`, separators |
| Lists.xaml | `ListBox.ThemeTiles`, `ListBoxItem.ThemeTile`, `TreeView.Expander` |
| Window.xaml | `Button.Caption`, `Button.CaptionClose`, `ToggleButton.Activity`, `Button.Activity`, `Border.Chip` |
| Others | `ScrollBars.xaml`, `Tabs.xaml`, `Progress.xaml`, `SqlEditor.xaml`, `QueryBuilder.xaml`, `ObjectIcons.xaml` |

Typography (`Theming/Typography.xaml`). Inter (UI) and Inter Display (titles), JetBrains Mono (code).
Sizes: Caption 11, Grid 12, Body 13, Code 13, Lead 15, Large 20, Title 28, Display 44.

Metrics (`design-tokens.json`, generated `Metrics.xaml`). Radius Small 4, Control 6, Menu 8, Panel 10,
Pill 999. Heights TitleBar 40, DialogTitleBar 36, Control 28, ControlLarge 32, MenuItem 28, TreeItem 24,
Tab 32, GridRow 28, StatusBar 24. Padding Button 12,0 and Input 8,4. No spacing tokens.

Motion (`Theming/MotionTokens.cs`). Fast 90 ms, Normal 150, Slow 240, Dialog 160, Shimmer 1600, Glow
24000; Standard cubic-bezier(0.2, 0, 0, 1) and Exit cubic-bezier(0.3, 0, 1, 1). Animated today: toggle
knob, tree chevron, tab line, activity indicator, input focus ring, dialog entrance, progress shimmer,
welcome glow. Hover and colour changes are instant on purpose.

Interactive states today. Hover and pressed swap brushes instantly (`Surface.Hover`,
`Surface.Pressed`); keyboard focus draws `Focus.Ring`; disabled controls render at 0.45 opacity;
selection uses `Surface.Selection` with a 2 px accent border on the active cell.

Themes. 27 palettes generated from `design-tokens.json`; Merlot (default) and Linen override every key.

### 1.2 Findings

These are the reasons the interface reads as a template, in order of impact.

1. Spacing is hand-typed. The views in `Features/`, `Shell/` and `MainWindow.xaml` hold 567 literal
   `Margin` and `Padding` values and use no spacing token. Many are off a 4 px grid (the most common
   value is `6`, used 60 times; `3`, `10` and `14` also appear). Rhythm cannot be consistent, and density
   modes are impossible until these become tokens.
2. The hierarchy is inverted. Section titles such as "Row differences" use `Text.Caption` (11 px,
   muted) while the grid headers beneath them are 12 px Medium. Every field has a label stacked above
   it, at almost the size of its value.
3. Expanders use WPF's default template. No themed `Expander` style exists, which is why the white
   circular chevrons look foreign (table data compare, and any other view that uses an `Expander`).
4. Empty states are large empty boxes. Result panes are drawn at full size before any result exists.
5. Primary actions are isolated. The primary button floats at the far edge, away from the inputs it acts
   on.
6. The interface does not respond. Hover is instant and binary, so the app feels static.
7. Progress is generic. Four views show an indeterminate `ProgressBar` (`ConnectDialog`,
   `SqlEditorView`, `TableDataView`, `WelcomeView`).
8. Shapes are timid. Radii 4, 6, 8 and 10 are too close together to express hierarchy;
   `ThemeRulesTests.Xaml_UsesNoPillRadius` forbids pills.
9. There are borders around inputs, panes and grids, which together read as boxes inside boxes.
10. There is no flagship theme. Every theme comes from the same generator, none is tuned by hand
    beyond Merlot and Linen.

## 2. Motion map

Principle: chrome moves, data does not. Motion explains a change in the interface (something opened,
moved, started or finished). It never decorates and never delays reading data.

### 2.1 Where motion is used

| Moment | What moves | Duration | Curve |
| --- | --- | --- | --- |
| Hover on any interactive element | state layer opacity 0 → 0.08 | 90 ms in, 150 ms out | Standard |
| Press | state layer opacity → 0.10 | 50 ms in, 150 ms out | Standard |
| Keyboard focus | focus ring opacity 0 → 1 | 90 ms | Standard |
| Toggle, checkbox | knob position, check mark | 150 ms | Standard |
| Disclosure (expander, tree chevron) | chevron rotates 0° → 90° | 150 ms | Standard |
| Tab switch | active indicator slides to the new tab; content cross-fades | 200 ms; 120 ms | Emphasized decelerate |
| Menu, dropdown, context menu, tooltip open | scale 0.96 → 1 from the anchor edge, opacity 0 → 1 | 150 ms | Emphasized decelerate |
| Same, closing | opacity 1 → 0 | 100 ms | Emphasized accelerate |
| Dialog and launcher open | scale 0.97 → 1, opacity 0 → 1 | 220 ms | Emphasized decelerate |
| Command palette open | translate Y -8 → 0, opacity 0 → 1 | 160 ms | Emphasized decelerate |
| Side panel shown | content opacity 0 → 1 (AvalonDock cannot animate the pane's size) | 120 ms | Standard |
| Result block appears (query, compare) | the block's opacity 0 → 1; the summary row translates Y 4 → 0 | 200 ms | Emphasized decelerate |
| Toast | translate Y 12 → 0, opacity 0 → 1; exit opacity → 0 | 200 ms; 150 ms | Emphasized decelerate; accelerate |
| Activity line while work runs | a flame segment travels along the island's top edge | 1400 ms per pass, 200 ms pause | Standard |
| Activity line when work ends | the segment widens to full width, then fades | 200 ms + 300 ms | Emphasized decelerate |

### 2.2 Where motion is never used

- Data: cells, rows, values, sorting, filtering, loading more rows, grid selection, staged-edit marks.
  They change instantly.
- Text input, the caret, the SQL editor's content, completion list filtering.
- Scrolling: native WPF scrolling, except the Explorer tree's mouse wheel glides at the High level (`Motion.SmoothScroll`).
- Theme, font and density changes: applied instantly.
- Window move, resize, maximise.
- Tree expansion: the chevron rotates; at High the children also ease down and fade in over 150 ms. Below High they appear instantly.
- Errors and validation messages: shown instantly.
- Brush colours: never animated (it would fight the live palette swap). Every hover or press effect is
  an opacity animation on a state layer.
- With the motion level at None, or Windows animations off (`MotionSettings.Current.IsEnabled == false`):
  every transition snaps to its end state, the activity line becomes a static 2 px bar, entrances are skipped.
  Lower levels play fewer tiers (see docs/theme.md, motion levels).

## 3. Design system brief

Every agent reads this section before any UI task.

### 3.1 Phoenix, the flagship palette

Hand-tuned. The values below are the ones checked against FireStudio's own rules
(`PaletteContrastTests`: WCAG AA text 4.5:1, marks 3:1, accent at least 0.08 from every status colour in
OKLab, tone separation). Three values changed from the first proposal because they failed a rule; the
corrections are listed under the table.

| Key | Value | Role |
| --- | --- | --- |
| `Brush.Surface.Window` | `#141217` | Canvas: window background, title bar, activity bar, status bar |
| `Brush.Surface.Panel` | `#1B191F` | Islands: panels and documents |
| `Brush.Surface.Input` (new key) | `#24212A` | Filled inputs and dropdowns |
| `Brush.Surface.Hover` | `#26232C` | Hovered rows where a full tint is used, chips |
| `Brush.Surface.Overlay` | `#2C2933` | Menus, popovers, command palette, launcher, tooltips in dark themes |
| `Brush.Surface.Selection` | `#3C2835` | Selected rows (accent at 16 % over the panel) |
| `Brush.Border.Subtle`, `Brush.Border.Default` | `#37333E` | Hairlines, only where tone cannot separate |
| `Brush.Border.Control` | `#736C7E` | Input indicator line, checkbox and radio outline (3.15:1 on the input fill) |
| `Brush.Text.Primary` | `#EEEAF2` | Values, titles |
| `Brush.Text.Secondary` | `#B9B2C1` | Labels, headers, secondary text |
| `Brush.Text.Muted` | `#9A93A5` | Hints, captions, NULL |
| `Brush.Accent`, `Brush.Border.Focus`, `Brush.Link` | `#EA74A6` | Selection marks, focus ring, links |
| `Brush.Text.OnAccent` | `#141217` | Text on an accent fill |
| `Color.Flame.Start`, `Color.Flame.Mid`, `Color.Flame.End` (new keys) | `#8A1D48`, `#E0445E`, `#F7A35C` | Activity line, logo, launcher only |

Corrections against the first proposal, each with the rule it failed:

- Raised `#24212A` → hover `#26232C`: a hover tone must be at least 0.04 from the panel in OKLab
  lightness; `#24212A` was 0.037. `#24212A` stays, as the input fill.
- Muted `#8F889A` → `#9A93A5`: muted text must reach 4.5:1 on every surface; it was 4.18:1 on the
  overlay. Now 4.82:1 on the overlay and 5.88:1 on the panel.
- Accent `#EC6F91` → `#EA74A6`: the accent must be at least 0.08 from the error colour (`#FF6B57`); it
  was 0.080, on the line. Now 0.106. It is 5.13:1 on the overlay, 6.69:1 under dark text.
- `Border.Control` is new: Phoenix inputs have no outline, but WCAG 1.4.11 still asks for a 3:1 boundary.
  The filled field's bottom indicator line carries it: `#736C7E` is 3.46:1 on the panel, 3.07:1 on the
  hover tone.

The flame's dark start (`#8A1D48`) is 2.1:1 on the canvas. That is acceptable because the activity line is
decorative: every running operation also reports its state in text, as it does today. Keys not listed
are derived by the generator and must pass the same tests. Other themes gain `Surface.Input` (equal to
their `Surface.Sunken`) and flame stops derived from their accent, so every theme keeps working.

The primary button is inverted: its fill is `Brush.Text.Primary` and its text `Brush.Surface.Window`
(15.7:1 in Phoenix). This works in every theme, light or dark, and frees the accent from buttons.

### 3.2 Typography

Typeface: Google Sans Flex (SIL OFL 1.1, released by Google on 2025-11-18). WPF cannot select axes of a
variable font, so static instances are generated with fontTools and bundled, as Inter is today:

| Family name in WPF | Instance | Weights | Used for |
| --- | --- | --- | --- |
| `Google Sans Flex` | text optical size (opsz 14), default width and roundness | 400, 500, 600 | `Font.UI` |
| `Google Sans Flex Display` | display optical size (opsz 36 or the axis maximum if lower) | 500, 600 | `Font.Display` |

If the font has no `opsz` axis, one family is generated and `Font.Display` points to it. Code stays in
JetBrains Mono (`Font.Code`); Inter stays bundled as a choice in the font picker.

Scale (sizes in device-independent pixels; WPF has no letter-spacing, so tight display spacing comes from
the display optical size, not from tracking):

| Key | Size | Weight | Line height (multi-line only) | Colour | Use |
| --- | --- | --- | --- | --- | --- |
| `FontSize.Caption` | 11 | 400 | 16 | Muted | Status bar, hints, counts |
| `FontSize.Grid` | 12 | 400 (headers 500) | 16 | Primary (headers Secondary) | Grid cells, labels, chips |
| `FontSize.Body` | 13 | 400 | 18 | Primary | Body, controls, menus |
| `FontSize.Lead` | 14 | 500 | 20 | Primary | Section titles inside a document ("Row differences") |
| `FontSize.Large` | 16 | 500 | 22 | Primary | Pane and dialog section titles |
| `FontSize.Title` | 22 | 500 | 28 | Primary | Dialog and page titles |
| `FontSize.Display` | 40 | 500 | 46 | Primary | Launcher only |

Rules:

- A label is always smaller or lighter than the value it labels: label 12 Secondary, value 13 Primary.
- A section title always outranks the headers inside it: section title 14/500 Primary, grid header 12/500
  Secondary.
- Numbers, dates, times, counts and durations use tabular figures (`Typography.NumeralAlignment="Tabular"`).
- Sentence case everywhere. No all-caps labels.
- Line height 1.4 applies to paragraphs only (`LineStackingStrategy="BlockLineHeight"`); single-line text
  keeps the font's own height so control heights do not change.

### 3.3 Spacing

A 4 px grid. Spacing tokens are generated from `design-tokens.json` into `Metrics.xaml`:

| Token | Value | Typical use |
| --- | --- | --- |
| `Space.1` | 4 | Icon to text inside a control, tight chip gaps |
| `Space.2` | 8 | Gap between related controls, list item padding |
| `Space.3` | 12 | Gap between groups in a row, island content inset (compact) |
| `Space.4` | 16 | Island content inset, gap between sections |
| `Space.6` | 24 | Dialog padding, gap between major sections |
| `Space.8` | 32 | Launcher padding |

Thickness tokens for the common patterns (also generated), for example `Inset.Island` (16,12),
`Inset.Dialog` (24), `Gap.Right.2` (0,0,8,0), `Gap.Bottom.2` (0,0,0,8), `Gap.Bottom.4` (0,0,0,16). The
full list is decided in task D0.2 from the values the views use, snapped to the grid. Value 2 is allowed
only for optical nudges inside templates, never in views.

### 3.4 Surfaces and shape

Tonal layering, from back to front: Window (canvas) → Panel (island) → Input or Hover → Overlay. A
surface is always lighter than the one it sits on in dark themes, darker or white-on-tint as today in
light themes.

- Islands have no border. 8 px of canvas separates two islands and an island from the window edge
  (today 6).
- Hairlines (`Border.Subtle`) only where two areas of the same tone meet and must be told apart: between a
  grid's header and its rows, between a pane's toolbar and its content.
- Shadows only on floating elements (menus, popovers, palette, toasts, launcher): one soft shadow token,
  0 8 24 at 40 % black in dark themes, 0 8 24 at 12 % in light themes.

Radius scale, by hierarchy:

| Token | Value | Use |
| --- | --- | --- |
| `Radius.Small` | 4 | Chips inside grids, checkbox, value chips |
| `Radius.Control` | 8 | Inputs (top corners), menu items, list and tree items, tabs |
| `Radius.Menu` | 12 | Menus, popovers, tooltips, toasts |
| `Radius.Panel` | 16 | Islands, dialogs' inner cards |
| `Radius.Pill` | half the height | Buttons, segmented controls, filter chips, the connection chip |

Nested radius: an element inside a rounded container uses the container's radius minus the padding
between them, never more. An item list inset 8 px inside a 16 px island uses 8; a menu item inset 4 px
inside a 12 px menu uses 8.

Windows 11 rounds top-level windows to 8 px; FireStudio does not try to change that, except the launcher
(section 3.8).

### 3.5 Components

State layer. Every interactive element (buttons, menu items, list and tree items, grid rows, tabs,
activity buttons, chips, inputs) has a named layer inside its template: a rectangle with the element's
corner radius, filled with the element's content brush (`Text.Primary`, or `Text.OnAccent` on an accent
fill), opacity 0 at rest, 0.08 on hover, 0.10 pressed or focused, 0.16 while dragging. Only its opacity
is animated, through `MotionVisualStateManager`.

Buttons (height 32, 28 in Compact):

| Style | Fill | Text | Shape | Rule |
| --- | --- | --- | --- | --- |
| `Button.Primary` | `Text.Primary` | `Surface.Window` | pill | One per view: the action the view exists for |
| `Button.Secondary` (rename of `Button.SecondaryLarge` at both sizes) | `Surface.Hover` | `Text.Primary` | pill | Other actions |
| `Button.Ghost` | none | `Text.Primary` | pill | Toolbar and inline actions |
| `Button.Icon` | none | `Text.Secondary` | 28 px circle | Icon-only actions; tooltip required |
| `Button.Danger` | none; `Button.DangerFilled` uses `Status.Error` with `Text.OnError` | `Status.Error` | pill | Always icon plus text |

Horizontal padding 16 (12 in Compact). Icon 16 px, 8 px from the text.

Inputs and dropdowns (filled field). Fill `Surface.Input`, top corners `Radius.Control`, bottom corners
square, no outline; a 1 px bottom indicator line in `Border.Control`. On keyboard or mouse focus the
indicator becomes 2 px `Accent` (it grows from the centre, `ScaleX` 0 → 1, 150 ms). Hover adds the state
layer. Placeholder in `Text.Muted`. Error: indicator in `Status.Error`, message below in `Text.Error`
with an icon. Dropdown chevron 16 px `Text.Secondary`, rotates 180° while open.

Disclosure (new implicit `Expander` style). Header: a 16 px chevron in `Text.Secondary` followed by the
header text, 12/500 Secondary; the whole header has a state layer with `Radius.Control`. No circle, no
border. The chevron points right when closed and down when open.

Grids. No vertical lines. One hairline under the header. Header 12/500 Secondary on the panel; column
separators appear only while the pointer is over the header row (resize affordance). Rows 28 high (24
Compact); hover uses the state layer; selection `Surface.Selection`, active cell 2 px accent border with
`Radius.Small`. Numbers right-aligned in tabular figures. Status columns show a 6 px dot in the status
colour followed by the status text. NULL as today (11 px Muted, not italic).

Menus and popovers. `Surface.Overlay`, `Radius.Menu`, 4 px inner padding, the floating shadow, no
border in dark themes (a `Border.Subtle` hairline in light themes). Items 28 high, `Radius.Control`, 8 px
horizontal padding, shortcut in `Text.Muted` right-aligned.

Tooltips. `Surface.Overlay` with `Text.Primary` in dark themes, replacing today's light tooltip in dark
themes (theme.md section 9 is updated in D1.1); light themes keep today's dark tooltip. `Radius.Menu`,
12 px text, 6 px by 8 px padding, 500 ms initial delay.

Tabs (document tabs). Inactive: no fill, `Text.Secondary`. Active: `Text.Primary`, a 2 px by 16 px pill
indicator in `Accent` under the label, sliding between tabs. Close button appears on hover and on the
active tab.

Chips (connection chip, filter chips, summary chips). Height 24, pill, `Surface.Hover` fill, 12 px text.
A selected filter chip uses `Surface.Selection` and `Text.Primary`.

Empty states. A result area that has no result shows one line of `Text.Muted` guidance centred in the
space (for example "Choose two tables, then compare."), or the area collapses entirely. Never a large
empty grid with headers.

Forms. Short setups (two to six inputs) use inline groups: the label is the field's placeholder or a 12
px label to its left in the same row. Long forms (object editors, Preferences) keep the left label column
from theme.md section 9.

### 3.6 The activity line

The signature element. A 2 px line at the top edge of the island whose work is running, clipped to the
island's top corners.

- While running: a segment 40 % of the island's width, filled with a horizontal gradient Flame.Start →
  Flame.Mid → Flame.End with transparent ends, travels left to right in 1400 ms (Standard curve), pauses
  200 ms, repeats.
- When the work ends, whatever the outcome: the segment widens to the full width in 200 ms, then the line
  fades in 300 ms. Errors are reported in text as today; the line never turns red.
- Reduced motion: a static full-width 2 px flame bar while running, removed at the end.
- It is decorative: hidden from UI Automation; the running state stays announced through the existing
  status texts (`AutomationProperties.LiveSetting`).
- One line per island. The status bar does not duplicate it.

### 3.7 Motion tokens

Extend `Theming/MotionTokens.cs` and `Motion.xaml`:

| Token | Value |
| --- | --- |
| `Motion.Micro` (rename of Fast) | 90 ms |
| `Motion.Short` (rename of Normal) | 150 ms |
| `Motion.Medium` | 200 ms |
| `Motion.Long` | 250 ms (replaces Slow 240) |
| `Motion.Dialog` | 220 ms |
| `Motion.ActivityPass` | 1400 ms |
| `Easing.Standard` | cubic-bezier(0.2, 0, 0, 1) (unchanged) |
| `Easing.EmphasizedDecelerate` | cubic-bezier(0.05, 0.7, 0.1, 1) |
| `Easing.EmphasizedAccelerate` | cubic-bezier(0.3, 0, 0.8, 0.15) |
| `Easing.Exit` | kept as an alias of EmphasizedAccelerate |

No springs: WPF has no spring animation, and the emphasized curves give the same damped, physical
settling without overshoot. Nothing bounces. Interaction transitions stay at or under 250 ms; only the
activity line and the existing ambient glow exceed it.

### 3.8 Windows and shell

- Title bar 40 px on the canvas. Window buttons 46 by 40 as today, close hover in `Status.Error`.
- Activity bar 44 px. Icons 20 px `Text.Secondary`; active: `Text.Primary` with a 3 by 16 px pill in
  `Accent` at the left edge.
- Status bar 24 px, 11 px `Text.Muted`, items separated by 16 px, no separators drawn.
- Launcher (new window, shown before the main window). 720 by 460, fixed size, centred, no resize, own
  chrome with 16 px corners (a `WindowStyle="None"` window with `AllowsTransparency`, acceptable for one
  small window). Left column 280 px on `Surface.Overlay` with the flame logo, "FireStudio" in Display
  40/500 and the version in Caption; right column on `Surface.Panel` with `Button.Primary` "New
  connection", `Button.Secondary` "Open .fdb file", then "Recent" (14/500) and up to eight recent
  connections (name 13 Primary, location and time 12 Muted, production marked with the existing chip).
  Enter opens the selected entry; Escape closes the launcher and opens an empty main window. A
  Preferences switch "Show launcher at startup" (on by default) and "Reopen last session instead".

### 3.9 Never do this

- No gradients except the flame on the activity line, logo and launcher, and the existing welcome glow
  until the welcome page is redesigned.
- No glassmorphism, blur or acrylic. No glows around controls. No neon.
- No cards for content that is a list or a table.
- No all-caps labels, no labels stacked above every field in short setups, no decorative eyebrow text.
- No identical radius on everything: use the radius table.
- No borders around islands, inputs or grids. A hairline needs a reason (section 3.4).
- No accent-coloured buttons. The accent marks selection, focus and links.
- No animated data, no animated brushes, no animation longer than 250 ms for an interaction.
- No literal colours, font sizes, radii or spacing in views: tokens only (rule tests enforce it).
- No native Windows title bar on any window, including development harnesses.
- No spinners. Running work shows the activity line; long operations also show progress text.

## 4. Ordered tasks

Tick a box when the step is done and verified; tick a task when every box under it is ticked. Scope lines
name the files a task touches; the spec for each step is in section 3.

### Progress

- [x] D0 Foundations that do not depend on the look
- [x] D1 Phoenix and type
- [x] D2 Surfaces and controls
- [x] D3 The pilot screen: table data compare
- [x] D4 Motion and the activity line
- [x] D5 Windows and shell
- [x] D6 Layout modes
- [x] D7 Propagation and finish

### How every task is worked

1. Read theme.md and section 3 of this document. Change theme.md first when the task changes a rule.
2. Work on a branch named after the task (`design/d0-2-spacing-tokens`).
3. Render the affected screens before changing anything (`./eng/snapshots.ps1`, docs/snapshots.md).
4. Implement. Keep every existing test passing; add the tests named in the task.
5. Render again, look at the before and after images side by side, fix what does not match the spec.
6. A second agent that has not seen the code reviews only the after images against section 3 and lists
   deviations; fix them.
7. Report as AGENTS.md asks, with the before and after image paths.

Every task also has these final checks, not repeated below: the solution builds with `eng\build.cmd`;
`eng/run-tests.ps1` passes; the affected screens were rendered in Phoenix (once it exists), Merlot and
Linen and reviewed.

### Phase D0: foundations that do not depend on the look

- [x] D0.1 Snapshot coverage
  - Scope: `tests/FireStudio.App.Tests/Snapshots/ScreenSnapshots.cs`, `docs/snapshots.md`
  - [x] SQL editor with a result grid and a statement selected
  - [x] Table data with staged edits (modified, added, deleted rows)
  - [x] Explorer with a database expanded to its tables
  - [x] Object editor, table form, with a column selected
  - [x] Schema compare with differences listed
  - [x] Query builder with two joined tables
  - [x] Preferences dialog content
  - [x] Connect dialog content
  - [x] Dependencies panel
  - [x] Database properties
  - [x] Each screen added to the table in docs/snapshots.md
  - [x] Check: every screen renders in Merlot and Linen without binding errors
- [x] D0.2 Spacing tokens
  - Scope: `Theming/design-tokens.json` (metrics), generated `Theming/Metrics.xaml`, `src/FireStudio.DesignTokens` only if needed, theme.md section 6
  - [x] List the distinct `Margin` and `Padding` values in the views and snap them (3 → 4, 6 → 8, 10 → 12, 14 → 16)
  - [x] Add `Space.1`, `Space.2`, `Space.3`, `Space.4`, `Space.6`, `Space.8` (section 3.3)
  - [x] Add the Thickness tokens the snapped values need (`Inset.Island`, `Inset.Dialog`, `Gap.*`)
  - [x] Regenerate with `eng/generate-tokens.ps1`
  - [x] Document the tokens in theme.md section 6
  - [x] Check: `eng/generate-tokens.ps1 -Check` and `DesignTokensTests` pass
- [x] D0.3 Margins and padding to tokens
  - Scope: every XAML file in `Features/`, `Shell/`, and `MainWindow.xaml`; `ThemeRulesTests.cs`
  - [x] Add the rule test: no literal `Margin` or `Padding` other than `0` in those folders (file and line in the message)
  - [x] Migrate `Features/SqlEditor/` (64 values)
  - [x] Migrate `Features/ObjectEditor/` (all eight forms and the editor view)
  - [x] Migrate `Features/Welcome/`
  - [x] Migrate `Features/Debugger/`
  - [x] Migrate `Features/SchemaCompare/` and `Features/TableDataCompare/`
  - [x] Migrate `Features/Preferences/`, `Features/Connect/`, `Features/BlobEditor/`, `Features/Metadata/`
  - [x] Migrate `Features/QueryBuilder/`, `Features/TableData/`, `Features/Explorer/`
  - [x] Migrate the remaining features (`Dependencies`, `History`, `Output`, `DatabaseProperties`, `DatabaseDocumentation`)
  - [x] Migrate `Shell/` and `MainWindow.xaml`
  - [x] Check: the rule test passes with no exclusions
  - [x] Check: before and after snapshots differ only by the snapping
- [x] D0.4 Themed disclosure (expander)
  - Scope: `Theming/Controls/Choices.xaml` or a new `Disclosure.xaml` merged in `Theme.xaml`, theme.md section 9
  - [x] Implicit `Expander` style: 16 px chevron, header 12/500 Secondary, state layer, no circle or border
  - [x] Chevron rotation 0° → 90° in 150 ms through `MotionVisualStateManager`
  - [x] Add the expander to the control gallery
  - [x] Document it in theme.md section 9
  - [x] Check: `TemplateMotionTests` cover the chevron (first state instant, changes animated, snaps with reduced motion)
  - [x] Check: no snapshot shows WPF's default expander

### Phase D1: Phoenix and type

- [x] D1.1 Specification update
  - Scope: theme.md sections 1, 3, 5, 6, 9, 12; roadmap.md (Design system section links here)
  - [x] Section 1: the Weightless direction and the new "never" list (section 3.9)
  - [x] Section 3: Phoenix as the flagship, Merlot kept
  - [x] Section 5: Google Sans Flex and the new scale
  - [x] Section 6: radius table, nested radius rule, pills allowed for buttons and chips, 8 px island gap
  - [x] Section 9: buttons, filled inputs, state layers, tooltips, chips, empty states, short forms
  - [x] Section 12: motion tokens and the activity line
  - [x] Link this document from roadmap.md's Design system section
  - [x] Check: superseded rules removed, not left beside the new ones
- [x] D1.2 Phoenix palette and new keys
  - Scope: `design-tokens.json`, `Theming/AppThemes.cs`, `src/FireStudio.DesignTokens`, generated palettes, theme picker
  - [x] Add `Surface.Input` to every palette (equal to `Surface.Sunken` unless overridden)
  - [x] Add `Color.Flame.Start`, `Color.Flame.Mid`, `Color.Flame.End` to every palette, derived from the accent
  - [x] Add Phoenix to the `AppTheme` enum
  - [x] Add Phoenix to `design-tokens.json` with the values of section 3.1 as overrides
  - [x] Regenerate the palettes
  - [x] Phoenix first in the picker's dark group
  - [x] Check: `PaletteContrastTests` and `DesignTokensTests` pass for every theme
  - [x] Check: Phoenix's generated XAML holds the exact values of section 3.1
- [x] D1.3 Google Sans Flex
  - Scope: `third_party/fonts/google-sans-flex/`, new `eng/generate-fonts.ps1`, `Theming/Fonts/`, `Theming/Typography.xaml`
  - [x] Download the font from Google Fonts; add `OFL.txt` and a README with source and version
  - [x] Inspect its axes with fontTools (confirm `opsz`)
  - [x] Write `eng/generate-fonts.ps1` to create the static instances of section 3.2
  - [x] Generate `Google Sans Flex` 400, 500, 600 and `Google Sans Flex Display` 500, 600
  - [x] Point `Font.UI` and `Font.Display` to them, Segoe UI as fallback
  - [x] Add `generate-fonts.ps1` to project-layout.md
  - [x] Check: test that "1111" and "8888" have the same width with tabular figures
  - [x] Check: every snapshot renders in Google Sans Flex
- [x] D1.4 Type scale
  - Scope: `Theming/Typography.xaml`, `Theming/Controls/Base.xaml`, views using the wrong text style
  - [x] Set the sizes of section 3.2 (Lead 14, Large 16, Title 22, Display 40)
  - [x] Update the text styles' weights and colours
  - [x] Move section titles inside documents from `Text.Caption` to `Text.Lead`
  - [x] Apply tabular figures to numbers, dates, times and counts where missing
  - [x] Check: no section title uses `Text.Caption`
  - [x] Check: in the table data compare and SQL editor snapshots, section titles outrank grid headers
- [x] D1.5 Font picker
  - Scope: `Features/Preferences/` (view model, dialog, `AppSettings.cs`), `Theming/AppearanceSettings.cs`
  - [x] Setting and storage for the interface font and the code font
  - [x] Interface font choices: Google Sans Flex, Inter, Segoe UI Variable
  - [x] Code font choices: JetBrains Mono, plus Cascadia Code and Cascadia Mono when installed
  - [x] Apply live by replacing `Font.UI`, `Font.Display` and `Font.Code`
  - [x] Preferences UI for both pickers
  - [x] Check: a change updates open views without restarting
  - [x] Check: the choice survives a restart; fonts that aren't installed aren't listed

### Phase D2: surfaces and controls

- [x] D2.1 Shape and islands
  - Scope: `design-tokens.json` (radii), `Theming/Docking.xaml`, `MainWindow.xaml`, `ThemeRulesTests.cs`
  - [x] Radii: Small 4, Control 8, Menu 12, Panel 16
  - [x] Islands without border, 16 px corners
  - [x] 8 px canvas gap between islands and at the window edge (today 6)
  - [x] Replace `Xaml_UsesNoPillRadius` with a rule allowing `Radius.Pill` only in button, chip and segmented styles
  - [x] Check: snapshots show borderless islands; the new rule passes
- [x] D2.2 State layers
  - Scope: `Buttons.xaml`, `Menus.xaml`, `Lists.xaml`, `DataGrid.xaml`, `Tabs.xaml`, `Window.xaml`, `Inputs.xaml`
  - [x] Shared state layer pattern (named element plus visual states) and its opacity values
  - [x] Buttons
  - [x] Menu items
  - [x] List and tree items
  - [x] Grid rows
  - [x] Tabs
  - [x] Activity bar and caption buttons
  - [x] Inputs and dropdowns
  - [x] Remove the instant hover and pressed brush swaps
  - [x] Check: a test asserts every interactive template has the state layer
  - [x] Check: `TemplateMotionTests` cover hover in and out
  - [x] Check: a palette swap while hovering shows no stale colour
- [x] D2.3 Buttons
  - Scope: `Theming/Controls/Buttons.xaml`, views using renamed styles
  - [x] `Button.Primary` as the inverted pill
  - [x] `Button.Secondary` replaces `Button.SecondaryLarge` at both heights; update its uses
  - [x] `Button.Ghost`, `Button.Icon` (28 px circle), `Button.Danger`, `Button.DangerFilled`
  - [x] `Button.PrimaryLarge` kept for the launcher only
  - [x] Add the rule test: at most one `Button.Primary` per view
  - [x] Update the control gallery
  - [x] Check: no view uses an accent-filled button
- [x] D2.4 Filled inputs and dropdowns
  - Scope: `Theming/Controls/Inputs.xaml`, ComboBox templates
  - [x] Filled field on `Surface.Input`, top corners rounded, no outline
  - [x] 1 px `Border.Control` bottom indicator
  - [x] Focus: 2 px accent indicator growing from the centre in 150 ms
  - [x] Placeholder, error state with message and icon
  - [x] Dropdown chevron rotating 180° while open
  - [x] Check: the contrast test covers `Border.Control` at 3:1 on the panel and input fill for every theme
  - [x] Check: the focus animation snaps with reduced motion
- [x] D2.5 Grids
  - Scope: `Theming/Controls/DataGrid.xaml`; status columns in table data compare, schema compare, dependencies
  - [x] Remove vertical lines; one hairline under the header
  - [x] Header column separators only while hovering the header row
  - [x] Row hover through the state layer; selection and active cell as in section 3.5
  - [x] Status cell template: 6 px dot plus text
  - [x] Use the status template in the three views
  - [x] Check: table data, SQL results and compare snapshots match section 3.5
- [x] D2.6 Menus, popovers, tooltips, tabs, chips
  - Scope: `Menus.xaml`, `Tabs.xaml`, `Window.xaml` (`Border.Chip`), tooltip style, `Overlay.Panel`
  - [x] Menus and popovers: overlay, 12 px radius, 4 px padding, floating shadow
  - [x] Menu items: 28 px, 8 px radius, muted shortcut text
  - [x] Tooltips: dark in dark themes, 12 px radius
  - [x] Tabs: pill indicator under the active tab, close button on hover
  - [x] Chips: 24 px pills
  - [x] Popup entrance and exit motion (section 2.1)
  - [x] Check: the gallery's popup images match; nested radii follow section 3.4

### Phase D3: the pilot screen, table data compare

- [x] D3.1 Table data compare redesign
  - Scope: `Features/TableDataCompare/` (view, view model), `Resources/Strings.resx`, its tests, snapshots
  - [x] Add the arrow-left-right icon through `eng/generate-icons.ps1`
  - [x] One-line setup row: left database and table, swap button, right database and table, Compare
  - [x] Swap command in the view model, with a test
  - [x] Options row: "Match key: ID" disclosure and the omitted columns disclosure
  - [x] Before comparing: result area collapsed, one muted guidance line
  - [x] While comparing: activity line (after D4.2, a static placeholder until then) and Cancel in place of Compare
  - [x] Counts in the view model (changed, only left, only right, identical), with tests
  - [x] Summary chips that filter the grid, with tests
  - [x] Differences grid with status dots, filling the width
  - [x] Detail panel on the right (360 px, resizable), shown only with a selection
  - [x] New strings in `Strings.resx`
  - [x] Check: before, running and results snapshots match the spec in Phoenix, Merlot and Linen
  - [x] Check: existing view model tests still pass
- [x] D3.2 Reference capture
  - [x] Mark the three table data compare images as the reference in docs/snapshots.md

### Phase D4: motion and the activity line

- [x] D4.1 Motion tokens
  - Scope: `Theming/MotionTokens.cs`, `Theming/Motion.xaml`, every use of renamed tokens
  - [x] Rename Fast, Normal, Slow to Micro, Short, Long (250 ms); add Medium 200, Dialog 220, ActivityPass 1400
  - [x] Add `EmphasizedDecelerate` and `EmphasizedAccelerate`; keep `Exit` as an alias
  - [x] Update every use
  - [x] Check: no old names remain; `TemplateMotionTests` pass
- [x] D4.2 Activity line control
  - Scope: new `Theming/ActivityLine.cs` and template, attached `Activity.IsRunning`, `Border.Pane`, document island in `Docking.xaml`
  - [x] Control with the running pass (40 % segment, 1400 ms, 200 ms pause)
  - [x] End animation (widen 200 ms, fade 300 ms)
  - [x] Reduced motion: static full-width bar
  - [x] Hidden from UI Automation
  - [x] `Activity.IsRunning` on `Border.Pane` and the document island
  - [x] Check: a test drives running → done, with and without reduced motion
- [x] D4.3 Running work wired to the line
  - [x] SQL editor runs and scripts
  - [x] Table data loads
  - [x] Table data compare
  - [x] Schema compare
  - [x] Connecting (Connect dialog and explorer)
  - [x] Database documentation export
  - [x] Debugger launch and explain plan
  - [x] Remove the indeterminate progress bars from `ConnectDialog`, `SqlEditorView`, `TableDataView`, `WelcomeView`
  - [x] Determinate progress (script files) with a flame-filled bar
  - [x] Check: no indeterminate `ProgressBar` remains in views
- [x] D4.4 Transitions
  - [x] Menus and popups
  - [x] Tab indicator slide and content cross-fade
  - [x] Side pane content fade-in
  - [x] Result blocks (query, compare)
  - [x] Dialogs at 220 ms
  - [ ] Toasts and the command palette, when they exist
  - [x] Check: each snaps with reduced motion; none animates data

### Phase D5: windows and shell

- [x] D5.1 Shell chrome
  - Scope: `MainWindow.xaml`, `Theming/Controls/Window.xaml`
  - [x] Title bar per section 3.8
  - [x] Activity bar: 20 px icons, accent pill for the active panel
  - [x] Status bar: 11 px muted, no separators
  - [x] Full main-window snapshot added
  - [x] Check: the main window snapshot matches section 3.8
- [x] D5.2 Launcher
  - Scope: new `Features/Launcher/`, `App.xaml.cs`, Preferences, strings, tests
  - [x] Launcher window (720 × 460, 16 px corners, own chrome)
  - [x] Brand column: logo, wordmark, version
  - [x] Actions: New connection, Open .fdb file
  - [x] Recent list (up to eight, production chip)
  - [x] Keyboard: arrows, Enter, Escape
  - [x] Startup flow in `App.xaml.cs` (skipped when a file is passed on the command line)
  - [x] Preferences: "Show launcher at startup", "Reopen last session instead"
  - [x] Check: snapshot in a dark and a light theme; keyboard-only use works
  - [x] D5.3 Welcome page
  - [x] When the app opens, just like in PhpStorm that a small loading window opens, the same should happen here, with a "Welcome to FireStudio" text,  then   the app opens to no editor open which is just a connect to a database pretty text and a small dropdown of the recent connections, if app hasnt been activated it should show days left on the trial
  with a gradient starting on red and ending in yellow with a white or black background depending on their them, default black
  - [ ] 

### Phase D6: layout modes

- [x] D6.1 Density
  - Scope: a Compact metrics dictionary, `AppearanceSettings.cs`, Preferences
  - [x] Compact values: Control 28, GridRow 24, TreeItem 22, Tab 30, button padding 12, island inset 12
  - [x] Live switch between Comfortable and Compact
  - [x] Preferences option
  - [x] Snapshots in both densities
  - [x] Check: no clipped text in either density on any snapshot screen
- [x] D6.2 Focus mode
  - [x] F11 command hides the activity bar and side panes
  - [x] F11 or Escape restores the exact previous layout
  - [x] View menu entry
  - [x] Check: tests for toggle and restore

### Phase D7: propagation and finish

- [x] D7.1 Screen passes, each checked against the table data compare reference
  - [x] SQL editor
  - [x] Table data
  - [x] Explorer
  - [x] Object editor forms
  - [x] Schema compare
  - [x] Query builder
  - [x] Preferences
  - [x] Other dialogs (Connect, blob editor, metadata, execution plan, debugger dialogs, choice)
  - [x] Dependencies
  - [x] Query history
  - [x] Output
  - [x] Database properties
  - [x] Database documentation
  - [x] Debugger and PSQL source
- [x] D7.2 Phoenix as the default theme
  - [x] New installations start in Phoenix; saved choices are kept
  - [x] Check: tests for the default and for a saved choice
- [x] D7.3 Accessibility pass
  - [x] Keyboard focus visible on every interactive element
  - [x] Every icon-only button has a tooltip and an automation name
  - [x] Check: a test enumerates icon-only buttons and asserts both
  - [x] Check: contrast tests pass for every theme
