# FireStudio design specification

The agreed look and feel of FireStudio (app and website). It is the source of truth for the
redesign: tokens in `src/FireStudio.App/Theming/`, control templates, icons, motion and the website
all follow it. How the theme is wired in code is in [architecture.md](architecture.md#theming).

Decided on 2026-12-02. Change it here first, then in code.

## 1. Direction

- **Personality:** calm, precise, premium, with a touch of warmth from the burgundy. A modern
  JetBrains-style IDE with the restraint of OpenAI's website: dark, quiet, very legible, very
  little colour, so every touch of colour stands out.
- **References (weight):** Antigravity / IntelliJ new UI "Islands" 45 % (structure and density:
  floating panels on a dark canvas, high-contrast text, scarce accents) · OpenAI and Bending
  Spoons 35 % (type first, space, almost monochrome, no decoration) · Google / Material 3 and
  Gemini 20 % (motion: scale + fade, soft curves, shimmer while loading).
  Secondary: Linear and Raycast (command palette), Zed (cleanliness).
- **Density:** medium by default; tree and data grid one step denser. A Compact/Normal setting
  comes later.
- **Never:** decorative gradients (one exception: a very faint burgundy radial glow on the
  welcome page and the website hero), hard shadows, borders everywhere, multicolour icons,
  low-contrast grey text, interaction animations over 300 ms, bounces or springs, modal popups
  for information that needs no decision, IBExpert-era chrome (Windows 2000 grey, crowded
  toolbars).

## 2. Brand

- **Name: FireStudio** everywhere, visible and internal (solution, projects, namespaces,
  executable, data folders). The old code name is gone; the only trace left on purpose is
  the DPAPI entropy string for saved passwords, so passwords saved before the rename still decrypt.
- **Brand colour:** burgundy `#8A1D48` (wine leaning to mulberry, hue 336°). It links to
  Firebird's fire without being the red of errors (coral, hue 7–9°). Rules: an error is never
  colour alone (always icon + text); the accent is never used for destructive actions.
- **Logo (provisional):** a geometric flame made of three stacked arcs that recall the discs of
  a database cylinder (two arcs at 16 px). One ink: burgundy on light, or off-white `#F2EDF0` on
  a burgundy plate for the app icon (rounded square, 22 % radius, like Windows 11 icons).
- **Wordmark:** "FireStudio" in Inter Display 600, tracking −2 %.

## 3. Themes

- **Merlot** (dark, default, designed first): near-black canvas tinted with wine, panels one
  step lighter, lit burgundy accent.
- **Linen** (light): warm off-white. Never pure white as a background; white only for inputs
  and menus.
- **Obsidian** (dark): charcoal and steel with an electric blue accent. Professional, everyday.
- **Nocturne** (dark): night blue and indigo with a soft violet accent.
- **Evergreen** (dark): forest green and natural black with an emerald accent.
- **Champagne** (light): ivory and champagne with a soft gold accent. Premium.
- **Graphite** (dark): industrial grey and charcoal with a muted lime accent. Technical minimalism.
- **Abyss** (dark): ocean blue and petrol with a cyan accent.
- **Nord** (dark): blue-grey with an ice-green accent. Nordic.
- **Ember** (dark): charcoal and dark brown with a copper accent. Warm and powerful.
- **Amethyst** (dark): violet black and plum with a lavender accent.
- **Sovereign** (dark): warm black and bronze with a champagne-gold accent. Discreet luxury.
- **Sakura** (dark): cherry black with a pastel pink accent.
- **Porcelain** (light): cool white and pearl grey with a steel-blue accent.
- **Sandstone** (light): sand and stone with a terracotta accent.
- **Sage** (light): natural white and botanical green with a sage accent.
- **Rosewater** (light): blush white and warm grey with a dusty-rose accent.
- Preferences: a picker of swatches, Dark themes above Light ones (each swatch is a miniature window
  drawn from that theme's own palette), and Follow Windows later. Default Merlot, in the app and on
  the website. Burgundy stays the **brand** colour (logo, website, Merlot); every other theme carries
  its own accent.
- Neutrals are tinted with the accent hue at very low saturation (4–8 %).
- Solid window background (no Mica). The app ignores the Windows accent colour.
- **Accessibility:** WCAG AA is mandatory: 4.5:1 for normal text, 3:1 for control boundaries,
  icons and focus indicators (WCAG 1.4.11). High contrast later (detect
  `SystemParameters.HighContrast`, load a palette made of system colours).
- More themes use the same keys, so each one is just an entry in `design-tokens.json` (section 4): the
  collection of fifteen in [theme-collection.md](theme-collection.md) came in steps (roadmap, "Theme
  collection"); its second part, [theme-collection-accessible.md](theme-collection-accessible.md), adds ten more accessible themes. **High Contrast** (Windows system colours) stays a later item.
- **The accent is never changed to pass a rule.** A theme's accent is used as the theme gives it, as
  `Brush.Accent`, whether it is a pastel on a dark theme or a gold on a light one. What adapts is
  what sits on and beside it: `Brush.Text.OnAccent` is the foreground on an accent fill (buttons,
  checkmarks, toggles, selected controls, docking), chosen per theme as white or the theme's darkest
  tone, whichever contrasts more (at least 4.5:1 on the accent and on its hover and pressed
  states); `Brush.Text.OnError` does the same on the error colour. Accent as text or as a thin
  mark keeps the pastel where it is legible on the surfaces, and otherwise uses its nearest shade
  of the same hue (`Accent.Text`, `Link`, `Accent.Indicator`).

## 4. Palettes

### How a palette is made

`Theming/design-tokens.json` is the single source. A theme there is a name, a kind (`dark` or
`light`), a tagline, **seven seed colours** (`canvas`, `panel`, `elevated`, `border`, `text`,
`muted`, `accent`) and optional `overrides`. `eng/generate-tokens.ps1` (the tool in
`src/FireStudio.DesignTokens`) derives every key of the palette from the seeds and writes
`Theming/Palettes/<Name>.xaml`; the same file's `metrics` write `Theming/Metrics.xaml`. The XAML is
committed and carries a "GENERATED" header; a test fails if it differs from what the JSON generates.
`Typography.xaml` stays hand-written, because its font families are pack URIs.

| Seed | Dark theme | Light theme |
| --- | --- | --- |
| `canvas` | `Surface.Window` (darkest) | `Surface.Window` (the canvas, a step darker than the islands) |
| `panel` | `Surface.Panel` (islands) | `Surface.Panel` (the lightest tone; the islands) |
| `elevated` | `Surface.Overlay` | `Surface.Hover` (`Overlay` and `Sunken` stay `#FFFFFF`) |
| `border` | `Border.Default` | `Border.Default` |
| `text`, `muted` | `Text.Primary`, `Text.Muted` | same |
| `accent` | `Accent` | `Accent` |

The rest is derived in OKLab/OKLCH: `Sunken`, `Hover`, `Pressed`, `Selection` (the panel toward the
accent), `Border.Subtle`, `Border.Control` (the muted tone shifted until it reaches 3:1), `Accent.Hover`
and `Accent.Pressed` (lightness steps that keep the foreground at 4.5:1; where there is no room to get
darker, as with a gold under dark text, pressed is lit instead), the foregrounds, `Accent.Text`, `Link`, `Accent.Indicator`,
the grid, row, editor, tooltip, scrollbar, shadow, close-button, docking and glow keys, and
`Theme.IsDark` (which picks AvalonDock's base theme and the picker's group). Status, object and syntax
colours come from a fixed set per kind (Merlot's for dark, Linen's for light), with
`Syntax.Keyword` = `Accent.Text`. An `overrides` entry wins over every rule and is how a theme fixes a
clash (a syntax colour too close to its accent, say). Merlot and Linen override **every** key, so
their values are exactly the ones in the tables below; the tool can derive them from the seeds
alone for comparison (`generate-tokens.ps1 -Report`).

### Contrast rules

`PaletteContrastTests` holds every palette to the same rules (WCAG 2.x AA), read from the
committed XAML; a failure names the theme, the two colours and the ratio:

- **4.5:1** for text: `Text.Primary`, `Secondary` and `Muted`, `Accent.Text`, `Link` and `Link.Hover` on every surface
  (Window, Panel, Sunken, Overlay, Hover); `Text.Primary` on `Selection` and the row tints; `OnAccent` on `Accent`,
  `Accent.Hover` and `Accent.Pressed`; `OnError` on `Status.Error`; `Window.CloseText` on the close
  button; the tooltip text; `Status.*` on Panel and Overlay; every `Syntax.*` on Panel and on the current line.
- **3:1** for marks: `Border.Control` on Panel and Sunken, `Border.Focus` and `Accent.Indicator` on the
  surfaces, `Object.*` on Panel.
- **Disabled** text (`Text.Primary` at the templates' 0.45 opacity) keeps at least **2.5:1** on a
  panel: WCAG exempts disabled controls, so this is a legibility floor, calibrated on Merlot (4.1:1)
  and Linen (2.9:1).
- **Distinct**: any two `Syntax.*` roles at least 0.04 apart in OKLab, and the accent at least
  0.08 from each `Status.*` colour, so an error, a warning and the brand are never confused.
- The accent in the palette is the one in the JSON, unchanged.

**Tone separation** (OKLab lightness, known-bugs #11). Contrast rules say nothing about whether a surface
can be told from the one it sits on, so a palette could pass them all and still draw its islands, hover rows,
separators, inputs and menus invisibly. Each of these is measured against `Surface.Panel` and calibrated on
the palettes that look right (the lowest value among them is in brackets):

- **Islands apart:** `Surface.Panel` is at least **0.03** lighter than `Surface.Window` (Amethyst 0.030; Merlot 0.033).
  Signed: the islands are the lighter step in every theme, dark or light.
- **Hover visible:** `Surface.Hover` at least **0.04** from the panel (Nord 0.043).
- **Separators visible:** `Border.Subtle` at least **0.05** from the panel (Ember 0.054).
- **Inputs and menus visible:** `Surface.Sunken` and `Surface.Overlay` each at least **0.015** from the panel
  (Amethyst and Ember 0.019). In a light theme both are white, so the panel must stay a step under white.

Deliberate changes to Merlot and Linen when the tokens landed (a test lists them; everything else
is value-identical to before): `Syntax.Comment` is a little lighter (`#8C8189` → `#8E838B`,
`#74686F` → `#72666D`) because the comment colour was just under 4.5:1 on the editor's current line
(4.45:1 and 4.48:1); and the new keys `Text.OnError` (Merlot: dark text on the coral error fill,
because white on it was 2.8:1), `Accent.Indicator`, `Window.CloseText` and `Theme.IsDark`.

### The collection themes

Seeds are the collection's values ([theme-collection.md](theme-collection.md)). A dark theme's Background is its
`canvas` and its Surface its `panel`. A **light** theme is the other way round: the collection's Surface
(the darker tone) is the `canvas` and the islands are the lightest tone, as in Linen. The four light
themes first had these two swapped, which drew their islands as dark as the canvas or darker (known-bugs
#11); the tone separation rules below now keep them apart. **Accents are exactly the collection's.**
Anything else that failed a rule was corrected in `design-tokens.json`, and is listed here.

| Theme | canvas | panel | elevated | border | text | muted | accent |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Obsidian | `#111318` | `#191C23` | `#222630` | `#303642` | `#E8EAF0` | `#929BAA` | `#78A9FF` |
| Nocturne | `#111426` | `#1A1E33` | `#242944` | `#353B5A` | `#ECEBFA` | `#A1A1BE` | `#A99BFF` |
| Evergreen | `#101C19` | `#182820` | `#20352A` | `#30493A` | `#E5EEE7` | `#9DAFA2` | `#91C99B` |
| Champagne | `#EEE9DC` | `#F7F4EC` | `#E5DECE` | `#D7CCB7` | `#352F24` | `#6A604F` (draft `#827866`) | `#B39454` |
| Graphite | `#191B20` | `#202329` | `#292D34` | `#3A3F48` | `#ECEEF0` | `#A0A5AD` | `#C3D477` |
| Abyss | `#101C29` | `#172636` | `#1E3144` | `#30475C` | `#E4EEF5` | `#9BAFBE` | `#62C6E8` |
| Nord | `#202A2C` | `#293638` | `#334346` | `#43575A` | `#E6EFEC` | `#A3B5B1` | `#8DC9BB` |
| Ember | `#211C19` | `#2B231F` | `#362B25` | `#4A3930` | `#F0E7DF` | `#B8A99D` | `#D9A46F` |
| Amethyst | `#191522` | `#211B2C` | `#2C243A` | `#41344F` | `#F0EAF5` | `#B4A5C0` | `#D0A1E8` |
| Sovereign | `#201B13` | `#2B251A` | `#383020` | `#50452E` | `#F2EBDD` | `#B8AA8E` | `#D6BD75` |
| Sakura | `#20151A` | `#291C23` | `#36242D` | `#50333F` | `#F5E9ED` | `#BCA3AC` | `#EE91A9` |
| Porcelain | `#E9EDF2` | `#F7F9FB` | `#DFE5ED` | `#C3CDD9` | `#242B36` | `#737F8F` | `#6486B5` |
| Sandstone | `#EBE6DC` | `#F8F5EF` | `#E3DCCF` | `#D7CEBE` | `#332E27` | `#81796D` | `#B17A50` |
| Sage | `#E7ECE4` | `#F8FAF6` | `#DDE5DA` | `#CBD7C9` | `#28352B` | `#718174` | `#648B70` |
| Rosewater | `#EEE6E5` | `#F9F6F5` | `#E6DAD9` | `#D9C9C8` | `#382B2E` | `#887579` | `#BD8293` |

Corrections, each because of the rule that failed:

- **Obsidian:** `Status.Info` `#58D1E5` (cyan). The standard blue info colour was 0.01 from the accent.
- **Nocturne:** `Status.Info` `#5CD0EA` (cyan, the standard blue was 0.07 from the violet accent) and
  `Syntax.Type` `#EAA4D2` (orchid, the standard violet was 0.04 from `Keyword`, which is the accent's text shade).
- **Evergreen:** `Status.Success` `#2FBF71` (a deeper green, 0.07 from the accent before) and `Syntax.String`
  `#E1CA74` (sand yellow, the standard green was 0.03 from `Keyword`).
- **Champagne:** the draft's muted `#827866` was 3.3:1 on the hover surface and 4.0:1 on the panel; `#6A604F` is the same
  hue and chroma, darker, and reaches 4.6:1 on every surface. The gold accent takes dark text
  (`OnAccent`), and `Accent.Text` and `Accent.Indicator` are a deeper gold where the accent itself is too
  pale on ivory.

- **Graphite and Abyss:** no corrections. Their closest pairs pass (Graphite's lime accent is 0.10 from
  Warning; Abyss's cyan accent is 0.09 from Info and 0.05 from `Keyword` against `Function`).
- **Nord:** `Status.Error` and `Syntax.Error` `#FF8E78` (the standard coral was 3.7:1 on the elevated surface),
  `Status.Info` `#81AEFD` (4.3:1 there), and `Syntax.Parameter` `#D9D88C` (the standard teal was 0.03 from
  `Keyword`, the accent's ice green).

- **Ember:** `Status.Warning` `#F0D54A` (lemon yellow; the standard amber was 0.06 from the copper accent).
- **Sovereign:** `Status.Warning` `#F28C28` (a stronger orange; the standard amber was 0.05 from the gold accent).
- **Amethyst and Sakura:** no corrections. Amethyst's closest syntax pair is `Keyword` / `Type` at 0.041
  (the minimum is 0.04) and Sakura's accent is 0.11 from the error colour.
- **Porcelain, Sandstone, Sage and Rosewater** (the collection's light themes): the `canvas` is the
  collection's darker Surface and the `panel` a near-white of the same hue (a touch lighter than the
  collection's Background, so the step reads: 0.037 to 0.045 in OKLab lightness), with `Surface.Hover` and
  `Surface.Overlay` as the elevated tone and white. Porcelain's `border` is `#C3CDD9` (the collection's
  `#CFD7E1` left the separators 0.043 from the panel). The `Surface.Panel` and `Surface.Hover` overrides are
  gone, because the seeds give those values now. Sage's panel is no longer pure white, which is what inputs
  and menus use (it was identical to them).
- **Porcelain:** darker muted text and syntax comments, and a darker foreground on the blue accent.
- **Sandstone:** darker muted/comment/row text, a darker accent foreground and a more distinct number syntax
  colour.
- **Sage:** darker muted text and syntax comments, and darker accent foreground and deleted-row text.
- **Rosewater:** darker muted/comment/row text and a darker accent foreground.

### Merlot and Linen

Keys already in `Theming/Palettes/*.xaml` keep their names; *new* keys must be added to the tool's
layout (`PaletteLayout.cs`).
Contrast was checked with the WCAG 2.x formula: every text colour is at least 4.5:1 on the
surfaces it is used on, and the accent, `Border.Control`, icons and focus are at least 3:1.

| Key | Merlot | Linen | Use |
| --- | --- | --- | --- |
| `Brush.Surface.Window` | `#121013` | `#ECE8E5` | Canvas behind the islands |
| `Brush.Surface.Panel` *new* | `#1A171A` | `#F7F5F3` | Islands |
| `Brush.Surface.Sunken` | `#151216` | `#FFFFFF` | Inputs, editor background |
| `Brush.Surface.Overlay` *new* | `#241F24` | `#FFFFFF` | Menus, dialogs, toasts |
| `Brush.Surface.Hover` *new* | `#2A242A` | `#E8E2DF` | |
| `Brush.Surface.Pressed` *new* | `#322B32` | `#DED6D2` | |
| `Brush.Surface.Selection` *new* | `#3D1C2B` | `#F0DAE3` | Selected row or item |
| `Brush.Overlay.Scrim` *new* | `#000000` at 50 % | `#1E181B` at 30 % | Behind dialogs |
| `Brush.Border.Subtle` *new* | `#2B252B` | `#E0D9D5` | Separators inside an island |
| `Brush.Border.Default` *new* | `#3B343B` | `#CFC6C1` | Menu and dialog edges (decorative) |
| `Brush.Border.Control` *new* | `#756A72` | `#8E8289` | Input, checkbox and radio outlines (3.4:1 on panels) |
| `Brush.Border.Focus` *new* | `#F08CB2` | `#8A1D48` | Focus ring |
| `Brush.Text.Primary` | `#F2EDF0` | `#1E181B` | |
| `Brush.Text.Secondary` | `#C4BAC0` | `#4B4046` | |
| `Brush.Text.Muted` | `#968B92` | `#6B5F66` | |
| `Brush.Text.OnAccent` | `#FFFFFF` | `#FFFFFF` | |
| `Brush.Link` | `#F08CB2` | `#8A1D48` | |
| `Brush.Link.Hover` | `#F6AFC9` | `#A0275A` | |
| `Brush.Accent` | `#BE3B6F` | `#8A1D48` | 3.1:1 or more on every surface; white text 5.2:1 |
| `Brush.Accent.Hover` | `#C64579` | `#A0275A` | |
| `Brush.Accent.Pressed` *new* | `#A6325F` | `#74173C` | |
| `Brush.Accent.Text` *new* | `#F08CB2` | `#8A1D48` | Accent as text or icon |
| `Brush.Status.Success` | `#4CC38A` | `#1A6E45` | |
| `Brush.Status.Warning` | `#E3AE3B` | `#855800` | |
| `Brush.Status.Error` | `#FF6B57` | `#B5341E` | |
| `Brush.Status.Info` *new* | `#7AA7F5` | `#2A57B8` | |
| `Brush.Status.Neutral` | `#968B92` | `#6B5F66` | |
| `Brush.Grid.Line` | `#2B252B` | `#E6E0DC` | |
| `Brush.Grid.RowAlternate` | `#1E1A1E` | `#F2EFEC` | Only when zebra rows are on |
| `Brush.Row.Modified` | `#2E2716` | `#FAF0D9` | Side mark: Warning |
| `Brush.Row.Added` | `#14291F` | `#E3F2E9` | Side mark: Success |
| `Brush.Row.Deleted` | `#33191A` | `#FBE5E1` | Side mark: Error |
| `Brush.Row.DeletedText` | `#B9A9AF` | `#6B5F66` | Struck through |
| `Brush.Tooltip.Background` *new* | `#E9E3E6` | `#2A2328` | Inverted against the theme |
| `Brush.Tooltip.Text` *new* | `#1E181B` | `#F2EDF0` | |

**Docking** (`DockTheme`): `Dock.Background` = `Surface.Window`, `Dock.Border` = transparent
(islands have no border), `Dock.Text` = `Text.Primary`, `Dock.TextSecondary` = `Text.Secondary`,
`Dock.TextMuted` = `Text.Muted`, `Dock.TabSelected` = `Surface.Panel`, `Dock.TabSelectedText` =
`Text.Primary` (plus the accent line), `Dock.TabInactive` = transparent.

**Object icons in the explorer** (muted; no type uses red or burgundy):

| Object | Merlot | Linen |
| --- | --- | --- |
| Table | `#8DAED8` | `#3E6596` |
| View | `#8CC7A4` | `#2F7650` |
| Procedure, function, package | `#B7A2E8` | `#6A4FB8` |
| Trigger | `#E3B862` | `#8A5D00` |
| Generator | `#9FB3BF` | `#506570` |
| Domain, exception, role, index | `Text.Secondary` | `Text.Secondary` |

**SQL syntax** (on `Surface.Panel`; theme "Merlot", structure of Darcula / Islands Dark and
Tokyo Night, keywords in the accent pink so the editor is recognisably FireStudio):

| Token | Merlot | Linen |
| --- | --- | --- |
| Keyword | `#F08CB2` | `#8A1D48` |
| String | `#9FD3A8` | `#2D7044` |
| Number | `#F2B482` | `#9A4A12` |
| Comment (italic allowed) | `#8C8189` | `#74686F` |
| Type, built-in function | `#B5A3F0` | `#5B3FB0` |
| Function call | `#8CC2F5` | `#1F5AA8` |
| Variable, parameter (`:param`) | `#7DD3C8` | `#0F6E68` |
| Operator, punctuation | `#C4BAC0` | `#4B4046` |
| Identifier | `Text.Primary` | `Text.Primary` |
| Syntax error | wavy underline `#FF6B57` | `#B5341E` |

**Connection colours:** each saved connection can have one of 8 muted tones from the same
family as the object colours (no red, no burgundy).

## 5. Typography

- **UI:** Inter (OFL), bundled as static TTFs: Regular 400, Medium 500, SemiBold 600 (WPF does
  not handle variable-font axes well). **Inter Display** (same family, OFL) for large titles.
- **Code:** JetBrains Mono (OFL). Ligatures off by default, on in Preferences. 13 px in the
  editor, 12 px in the grid and the log.
- **Scale (app):** 11 caption · 12 secondary and grid · 13 body · 15 panel subtitle · 20 dialog
  title · 28 page title · 44 welcome hero. Minimum 11 px.

  | Token | Size | Use |
  | --- | --- | --- |
  | `FontSize.Caption` | 11 | Footers, labels |
  | `FontSize.Grid` *new* | 12 | Data grid, log, secondary text |
  | `FontSize.Body` | 13 | Body |
  | `FontSize.Code` | 13 | SQL editor |
  | `FontSize.Lead` | 15 | Panel subtitle |
  | `FontSize.Large` | 20 | Dialog title |
  | `FontSize.Title` | 28 | Page title |
  | `FontSize.Display` | 44 | Welcome hero (Inter Display) |

- **Line height:** 1.4 for body text, 1.15 for titles. **Tracking:** −1 % from 20 px, −2.5 % on
  the hero.
- **Weights:** titles and heroes Medium 500 (large and light, like OpenAI); SemiBold 600 only
  for occasional emphasis (group headers, a key figure). Never 700 or more in the app.
- **Numbers:** tabular figures (`Typography.NumeralAlignment="Tabular"`) for numbers, dates and
  times; numbers right-aligned, text left-aligned.

## 6. Shape and space

| Token | Value | Use |
| --- | --- | --- |
| `Radius.Small` | 4 | Checkbox, active cell, grid chips |
| `Radius.Control` | 6 | Buttons, inputs, dropdowns, tooltips, list and menu item hover |
| `Radius.Menu` | 8 | Menus, open dropdowns, toasts |
| `Radius.Panel` | 10 | Islands |
| `Radius.Dialog` | 12 | Dialogs |
| `Radius.Pill` | 999 | Website only. Never in the app: WPF scales a radius larger than the element to an ellipse, so a wide, short chip or button is drawn as a lens (known-bugs #10; `ThemeRulesTests.Xaml_UsesNoPillRadius`) |
| `Space.1`, `.2`, `.3`, `.4`, `.6`, `.8` | 4, 8, 12, 16, 24, 32 | Scalar spacing in device-independent pixels |
| `Gap.Island` | 6 (4 compact) | Gap between islands |
| `Height.Control` | 28 | Buttons, inputs (32 in dialogs: `Height.ControlLarge`) |
| `Height.TitleBar` | 40 | |
| `Height.Tab` | 32 | |
| `Height.StatusBar` | 24 | |
| `Height.TreeItem` | 24 (22 compact) | |
| `Height.GridRow` | 28 (24 compact) | |
| Menu item | 28 | |

- **Islands:** the canvas (`Surface.Window`) is the darkest tone. Explorer, documents and output
  are panels with 10 px corners, 6 px apart, no border. Inside an island, separate by tone and,
  where needed, a 1 px `Border.Subtle` line. Title bar and status bar sit on the canvas, outside
  the islands.
- **Shadows only on floating elements.** Merlot: elevation is shown by a lighter surface
  (`Surface.Overlay`) + 1 px `Border.Default` + black shadow at 40 %, blur 24. Linen: soft shadow
  tinted with the text colour (`#1E181B` at 12–16 %), blur 16–24, offset y 4–8. Never pure black.

### Spacing tokens

`eng/generate-tokens.ps1` generates `Space.*`, `Inset.*`, and `Gap.*` in `Theming/Metrics.xaml`
from `Theming/design-tokens.json`. Use `Space.*` for scalar sizes and `Inset.*` or `Gap.*` for
`Margin` and `Padding`, which require a WPF `Thickness`. Use `DynamicResource` in XAML.
Use a `Thickness` token for fixed margins and padding in `Features/`, `Shell/`, and `MainWindow.xaml`.
Use literal `0` for empty spacing and bindings for values supplied at runtime.

- `Inset.Island` gives island content 16 px horizontally and 12 px vertically. `Inset.Dialog`
  provides a 24 px inset on all sides. `Inset.All.n` sets all four edges, and `Inset.h.v` sets
  horizontal and vertical pairs. The numbers in these keys count 4 px steps.
- `Gap.<side>.n` sets one edge. `Gap.Horizontal.n` and `Gap.Vertical.n` set an opposing pair.
  `Gap.Edges.l.t.r.b` sets mixed edges in WPF order (left, top, right, bottom). Each number counts
  4 px steps. The table-row and Welcome bleed tokens name their specific layout roles.
- Use literal `0` for an entirely empty thickness. A 2 px optical adjustment belongs inside a
  control template. The control styles have their own `Padding.Button` and `Padding.Input` metrics.

### D0.2 view spacing inventory

The audit covers 575 `Margin` and `Padding` declarations in 36 XAML files under `Features/`,
`Shell/`, and `MainWindow.xaml`, including local style setters. The table records the original
literals and their D0.3 replacements. Snap each nonzero edge to the nearest
nonzero multiple of 4 px, rounding ties away from zero and preserving the sign. This maps 1–3
to 4, 5 to 4, 6–7 to 8, 10 to 12, and 14 to 16. Zero edges stay at zero.

| Original literals | Snapped thickness | Resource |
| --- | --- | --- |
| `0,0,0,4` | `0,0,0,4` | `Gap.Bottom.1` |
| `0,0,0,6`, `0,0,0,8` | `0,0,0,8` | `Gap.Bottom.2` |
| `0,0,0,10`, `0,0,0,12` | `0,0,0,12` | `Gap.Bottom.3` |
| Specified in the roadmap | `0,0,0,16` | `Gap.Bottom.4` |
| `0,0,0,18` | `0,0,0,20` | `Gap.Bottom.5` |
| `0,2,0,8`, `0,4,0,8` | `0,4,0,8` | `Gap.Edges.0.1.0.2` |
| `0,2,0,12`, `0,4,0,10` | `0,4,0,12` | `Gap.Edges.0.1.0.3` |
| `0,1,6,0`, `0,1,7,0`, `0,1,8,0`, `0,5,6,0` | `0,4,8,0` | `Gap.Edges.0.1.2.0` |
| `0,2,12,2` | `0,4,12,4` | `Gap.Edges.0.1.3.1` |
| `0,2,14,2` | `0,4,16,4` | `Gap.Edges.0.1.4.1` |
| `0,8,0,4` | `0,8,0,4` | `Gap.Edges.0.2.0.1` |
| `0,10,0,2` | `0,12,0,4` | `Gap.Edges.0.3.0.1` |
| `0,10,0,8` | `0,12,0,8` | `Gap.Edges.0.3.0.2` |
| `0,16,0,6` | `0,16,0,8` | `Gap.Edges.0.4.0.2` |
| `0,18,0,6`, `0,20,0,6` | `0,20,0,8` | `Gap.Edges.0.5.0.2` |
| `4,0,4,4` | `4,0,4,4` | `Gap.Edges.1.0.1.1` |
| `2,0,6,0` | `4,0,8,0` | `Gap.Edges.1.0.2.0` |
| `4,0,8,4` | `4,0,8,4` | `Gap.Edges.1.0.2.1` |
| `2,4,0,6` | `4,4,0,8` | `Gap.Edges.1.1.0.2` |
| `2,6,0,2` | `4,8,0,4` | `Gap.Edges.1.2.0.1` |
| `8,0,4,4` | `8,0,4,4` | `Gap.Edges.2.0.1.1` |
| `8,0,8,6` | `8,0,8,8` | `Gap.Edges.2.0.2.2` |
| `6,4,0,0`, `8,4,0,0` | `8,4,0,0` | `Gap.Edges.2.1.0.0` |
| `8,4,0,4` | `8,4,0,4` | `Gap.Edges.2.1.0.1` |
| `6,2,6,6` | `8,4,8,8` | `Gap.Edges.2.1.2.2` |
| `8,6,8,4` | `8,8,8,4` | `Gap.Edges.2.2.2.1` |
| `10,0,4,0` | `12,0,4,0` | `Gap.Edges.3.0.1.0` |
| `12,0,12,4` | `12,0,12,4` | `Gap.Edges.3.0.3.1` |
| `12,0,12,6`, `12,0,12,8` | `12,0,12,8` | `Gap.Edges.3.0.3.2` |
| `12,0,12,12` | `12,0,12,12` | `Gap.Edges.3.0.3.3` |
| `12,2,12,6`, `12,4,12,6` | `12,4,12,8` | `Gap.Edges.3.1.3.2` |
| `12,8,8,6` | `12,8,8,8` | `Gap.Edges.3.2.2.2` |
| `12,8,12,10` | `12,8,12,12` | `Gap.Edges.3.2.3.3` |
| `14,0,8,0`, `16,0,6,0` | `16,0,8,0` | `Gap.Edges.4.0.2.0` |
| `16,0,16,6`, `16,0,16,8` | `16,0,16,8` | `Gap.Edges.4.0.4.2` |
| `16,0,16,10`, `16,0,16,12` | `16,0,16,12` | `Gap.Edges.4.0.4.3` |
| `16,0,16,16` | `16,0,16,16` | `Gap.Edges.4.0.4.4` |
| `16,4,16,12` | `16,4,16,12` | `Gap.Edges.4.1.4.3` |
| `16,12,16,8` | `16,12,16,8` | `Gap.Edges.4.3.4.2` |
| `16,14,16,10` | `16,16,16,12` | `Gap.Edges.4.4.4.3` |
| `22,0,0,4` | `24,0,0,4` | `Gap.Edges.6.0.0.1` |
| `24,4,0,0` | `24,4,0,0` | `Gap.Edges.6.1.0.0` |
| `24,6,0,0` | `24,8,0,0` | `Gap.Edges.6.2.0.0` |
| `26,2,0,8` | `28,4,0,8` | `Gap.Edges.7.1.0.2` |
| `6,0`, `8,0` | `8,0` | `Gap.Horizontal.2` |
| `10,0`, `12,0,12,0` | `12,0` | `Gap.Horizontal.3` |
| `4,0,0,0` | `4,0,0,0` | `Gap.Left.1` |
| `6,0,0,0`, `8,0,0,0` | `8,0,0,0` | `Gap.Left.2` |
| `10,0,0,0`, `12,0,0,0` | `12,0,0,0` | `Gap.Left.3` |
| `14,0,0,0`, `16,0,0,0` | `16,0,0,0` | `Gap.Left.4` |
| `0,0,4,0`, `0,0,5,0` | `0,0,4,0` | `Gap.Right.1` |
| `0,0,6,0`, `0,0,8,0` | `0,0,8,0` | `Gap.Right.2` |
| `0,0,10,0`, `0,0,12,0` | `0,0,12,0` | `Gap.Right.3` |
| `0,0,14,0`, `0,0,16,0` | `0,0,16,0` | `Gap.Right.4` |
| `0,0,18,0`, `0,0,20,0` | `0,0,20,0` | `Gap.Right.5` |
| `0,0,24,0` | `0,0,24,0` | `Gap.Right.6` |
| `-4,0` | `-4,0` | `Gap.TableRowBleed` |
| `0,2,0,0`, `0,4,0,0` | `0,4,0,0` | `Gap.Top.1` |
| `0,6,0,0`, `0,8,0,0` | `0,8,0,0` | `Gap.Top.2` |
| `0,10,0,0`, `0,12,0,0` | `0,12,0,0` | `Gap.Top.3` |
| `0,16,0,0` | `0,16,0,0` | `Gap.Top.4` |
| `0,24,0,0` | `0,24,0,0` | `Gap.Top.6` |
| `0,28,0,0` | `0,28,0,0` | `Gap.Top.7` |
| `0,34,0,0`, `0,36,0,0` | `0,36,0,0` | `Gap.Top.9` |
| `0,40,0,0` | `0,40,0,0` | `Gap.Top.10` |
| `0,1`, `0,2`, `0,2,0,2`, `0,2,0,4`, `0,3`, `0,4`, `0,4,0,4` | `0,4` | `Gap.Vertical.1` |
| `0,8,0,8` | `0,8` | `Gap.Vertical.2` |
| `-10,0,0,2` | `-12,0,0,4` | `Gap.WelcomeConnectionBleed` |
| `-90,-60,0,0` | `-92,-60,0,0` | `Gap.WelcomeGlow` |
| `6,4,6,2`, `8,2`, `8,2,8,4`, `8,4` | `8,4` | `Inset.2.1` |
| `10,6`, `10,7`, `12,8`, `12,8,12,6`, `12,8,12,8` | `12,8` | `Inset.3.2` |
| `4`, `4,2`, `4,3` | `4` | `Inset.All.1` |
| `6,6`, `8`, `8,6` | `8` | `Inset.All.2` |
| `12` | `12` | `Inset.All.3` |
| `14`, `16` | `16` | `Inset.All.4` |
| `20` | `20` | `Inset.All.5` |
| Specified in the roadmap | `24` | `Inset.Dialog` |
| `16,12,16,12` | `16,12` | `Inset.Island` |
| `48,40` | `48,40` | `Inset.Welcome` |
| `0` | `0` | Literal `0` |

## 7. Icons

- **Lucide** (ISC). SVGs are converted to `Geometry` in one `Theming/Icons.xaml` and drawn by an
  `Icon` control. The licence goes in `third_party/`.
- Stroke icons, effective stroke 1.5 px, round caps. 16 px in tree, menus, tabs and buttons;
  20 px in the activity bar; 32 px in empty states.
- Monochrome (text colour); accent only when active. The explorer adds the muted per-type tint
  (section 4).
- Icons in toolbars, the tree and main actions; in menus only where they help.

## 8. Window and layout

- **Title bar:** custom (`WindowChrome`), 40 px, on the canvas. Left: logo + integrated menu.
  Centre: a search box (6 px corners) that opens the command palette ("Search or run a command  Ctrl K") and a
  chip with the active connection (its colour dot + alias; `Border.Chip`, a rectangle with 6 px corners like every chip in the app). Right: window buttons with the
  standard Windows hover (close `#C42B1C` is the system convention and allowed). **Must support
  Windows 11 Snap Layouts** on maximise (answer `HTMAXBUTTON` in `WM_NCHITTEST`).
- **Dialog title bar:** every other window draws its own too (`Window.Dialog`), because Windows'
  standard bar stays light in a dark theme. 36 px (`Height.DialogTitleBar`) on `Surface.Window`:
  the title in `Text.Primary` at the left (`Text.Muted` while the dialog is inactive) and only a
  close button at the right, with the same red hover as the main window's. A 1 px `Border.Default`
  frame (`Border.Subtle` while inactive) surrounds the dialog, which can be dragged by its bar and
  resized by its edges when it is resizable. It follows a palette swap while open.
- **Menu:** integrated in the title bar, plus the command palette. A Preferences option folds it
  into a single menu button (like IntelliJ's new UI).
- **Command palette:** Ctrl+K (main), Ctrl+Shift+P (alias), double Shift optional. Centred at the
  top, 640 px wide, over the content. Groups: Commands, Objects, Connections, Recent. Fuzzy
  search, shortcuts right-aligned. Built on the existing `CommandRegistry`.
- **Layout:** a thin activity bar (44 px) on the left, on the canvas, then the side panel, the
  documents and the output at the bottom, each in its own island. Docking stays. The panel toggles
  stack from the top; the **Preferences gear** (`Icon.Settings`, `Button.Activity`: 36 px, muted icon that
  brightens on hover, 6 px hover surface, no indicator bar) is pinned at the bottom, like VS Code's, with
  the tooltip "Preferences (Ctrl+,)". Preferences is not in the menu.
- **Docking:** docked panels are drawn as islands. Own docking indicators (drop zone with the
  accent at 16 % and an accent border), shown only while dragging.
- **Document tabs:** editor style inside the documents island. Inactive: no background,
  `Text.Secondary`. Active: `Text.Primary` + 2 px accent line at the bottom. Hover:
  `Surface.Hover`, 6 px corners. Document-type icon on the left. Close button on hover and on the
  active tab; documents with unsaved changes show a dot instead. A thin line in the connection's
  colour marks the tabs of that connection.
- **Status bar:** 24 px on the canvas, 12 px `Text.Secondary`. Left: status dot + connection
  (alias, server), transaction state. Right: rows, query time, character set, ODS. Colour only in
  occasional chips (open transaction = amber chip, lost connection = error chip). Never the whole
  bar coloured.
- **Welcome page:** a hero greeting in Inter Display 44/500 ("Good evening.") and a secondary
  line ("Open a database to get started."), with the faint burgundy radial glow drifting slowly
  behind it (20–30 s cycle, off with reduced motion). Below: two large buttons with 6 px corners
  (Connect primary, Open .fdb secondary), saved connections as card rows with their colour,
  recent databases and 3–4 shortcuts.

## 9. Components

- **Buttons:** primary filled with the accent (one per view; the burgundy is the seal of the main
  action). 6 px corners in the app, the welcome page's large buttons included; pills on the website. Secondary: tonal,
  `Surface.Hover`, no border. Ghost: text only, tonal hover. Danger: error-coloured text; filled
  with the error colour on the final confirmation. Icon only: a ghost button as wide as it is
  tall, icon in `Text.Secondary`, always with a tooltip.
- **Text fields:** `Border.Control` on `Surface.Sunken` (one step below the panel). Hover:
  border one step lighter. Focus: `Border.Focus` + 2 px outer ring (accent at 35 %). Error: error
  border + message with an icon below. Placeholder in `Text.Muted`.
- **Checkbox** 16 px, 4 px corners, filled with the accent when checked. **Toggle** 32 × 18 px
  rounded rectangle (6 px corners, a rounded-square knob); toggles in Preferences, checkboxes in forms.
- **Disclosure** uses the implicit `Expander` style. The whole header toggles the content. It has a
  16 px Lucide chevron and 12 px Medium 500 text in `Text.Secondary`, with a rounded tint for hover,
  press and focus. The header has no resting fill or outline. The chevron turns from right to down
  in 150 ms with Standard easing. The initial state and reduced-motion changes apply immediately.
  Keyboard focus uses the shared focus ring.
- **Menus and context menus:** `Surface.Overlay`, 8 px corners, 1 px `Border.Default`, soft
  shadow, 4 px inner padding, 28 px items with a 6 px rounded hover inset (like Gemini or macOS),
  shortcuts in `Text.Muted` with tabular figures, separators with 4 px margin, submenus open after
  150 ms.
- **Tooltips:** inverted against the theme (dark in Linen, light in Merlot), 6 px corners, 12 px
  text, max 320 px wide, 400 ms delay; once one is showing, neighbours appear immediately
  (`ToolTipService.BetweenShowDelay`).
- **Dialogs:** short dialogs as overlays inside the main window over a scrim; large editors as
  real windows. 12 px corners; appear with scale 0.98 → 1 + fade in 160 ms. Primary button on the
  right; Enter = primary, Esc = cancel.
- **Notifications:** inline for errors in the current task; toasts for background events. Toasts
  bottom right, above the status bar: 360 px, `Surface.Overlay`, status icon and an optional
  action ("View", "Undo"). They hide after 5 s; errors stay until closed. At most 3 stacked.
- **Empty states:** 32 px Lucide icon in `Text.Muted`, 15 px title, one line of explanation and a
  button.
- **Loading:** a thin progress bar for operations, skeletons for lists and tables. Long queries:
  a shimmer sweep along the 2 px bar; skeletons with a soft shimmer in 1.6 s cycles. Spinners only
  inside buttons.
- **Scrollbars:** 6 px, 10 px on hover, thumb `Text.Muted` at 40 % (70 % on hover), no arrows, no
  visible track.
- **Keyboard focus:** 2 px ring in `Border.Focus` with a 2 px gap, keyboard only
  (`FocusVisualStyle`).
- **Panes:** a secondary area inside a document (query results, the DDL preview of an object
  editor, the query builder's lower tabs) is a card, `Border.Pane`: `Surface.Panel` with a 1 px
  `Border.Subtle` frame and `Radius.Panel` corners, 12 px from the document's edges (16 px in
  forms). What it holds is clipped to the rounded inner edge (`RoundedClip`), so a grid's square
  header never pokes out. A pane that can be empty says so: a 32 px muted icon, a title, one line
  of explanation and a secondary button (the SQL editor's results before the first run). The frame
  and the tone are what show where the area starts and ends; without them the results blend into
  the editor above (known bug #5).
- **Splitters** between two areas of a document (`GridSplitter.Pane`): a 12 px grip with a small
  handle (32 × 4 px, `Radius.Small`, 4 × 32 for a vertical one) that is always visible in
  `Border.Default`, `Text.Muted` on hover and `Border.Focus` while dragging. The colours change
  at once. Every splitter in a view uses this style (a rule test checks it). Where the rows can be
  squeezed (the SQL editor's editor and results) they are proportional (3\* and 2\*) with a
  minimum each, so the pane never runs past the bottom of a short window.
- **Forms** (object editors, settings): labels in a left column in `Text.Secondary`, centred on
  their input, 16 px before it; inputs 4 px apart; hints under the input in 11 px caption; content
  at most 640 px wide, aligned left. Values typed as code (numbers, names, SQL) use the code font.

## 10. Data grid

- Rows 28 px (24 compact). Horizontal lines only, very subtle (`Grid.Line`), no zebra (optional
  in Preferences). Vertical lines only in the header, for resizing.
- **Header:** type icon + name on `Surface.Panel`, 12 px Medium 500, `Text.Secondary`; full type in
  the tooltip; key icon on the primary key, link icon on foreign keys. Option: type as a second
  line, 11 px `Text.Muted`.
- **NULL:** "NULL" 11 px in `Text.Muted`, not italic. An empty string shows empty, so it is never
  confused with NULL. BLOBs as a chip: "BLOB · 12 KB".
- **Selection:** active cell with a 2 px accent border (2 px corners); row on `Surface.Selection`;
  the active column header and row number in `Text.Primary` on `Surface.Hover`.
- **Row numbers:** 44 px column, `Text.Muted`, tabular figures, right-aligned. Columns can be
  frozen from the header's context menu; frozen primary key optional.
- **Staged edits:** a very subtle background + a 3 px side mark on the left edge + an icon in the
  row-number column (pencil = modified, plus = added, minus = deleted). Deleted rows are struck
  through and dimmed.

## 11. SQL editor (Phase 2)

Line numbers and current line, yes; minimap, no. Subtle indent guides, matching bracket, yes;
visible whitespace, no. Colours in section 4, as `Brush.Syntax.*` in the palettes (Type and
built-in functions share `Brush.Syntax.Type`; a Firebird error position gets the wavy
`Brush.Syntax.Error` underline). The editor's own chrome:

| Token | Merlot | Linen | Use |
| --- | --- | --- | --- |
| `Brush.Editor.CurrentLine` | `#211D21` | `#EFEBE8` | The caret's line, a band without a border |
| `Brush.Editor.BracketMatch` | `#4D968B92` | `#4D8E8289` | The bracket at the caret and its pair |
| `Brush.Editor.IndentGuide` | `#2B252B` | `#E0D9D5` | Indent guides, one per indent step (4 spaces) |
| `Brush.Editor.SearchMatch` | `#59E3AE3B` | `#66E3AE3B` | Search matches: amber, apart from the selection |

While a debug run is paused (the Debug panel, `docs/plans/procedure-trigger-debugger.md`), the editor
marks the statement it is at and the statements of the callers waiting for it. Both are a faint wash of
the accent over `Surface.Panel` that every syntax colour must stay readable on (`ContrastRules`): where one would not, the
wash takes the largest share of the accent that it still reads on, so in some themes the band is fainter and the arrow carries the position; the
arrow in the gutter is `Accent.Indicator` and a breakpoint is `Status.Error`, never colour alone:

| Token | Derivation | Use |
| --- | --- | --- |
| `Brush.Debug.CurrentStatement` | `Mix(Panel, Accent.Indicator, 0.14)`, or less | The statement a paused run is at |
| `Brush.Debug.CallerStatement` | `Mix(Panel, Accent.Indicator, 0.07)`, or less | The statement of a caller that waits for the callee |

The search panel (Ctrl+F) floats at the editor's top right as an overlay island: the query, match
case / whole words / regular expression switches (`Aa`, `ab`, `.*`), previous, next and close.

## 12. Motion

| Token | Value | Use |
| --- | --- | --- |
| `Motion.Fast` | 90 ms | Hover, colour |
| `Motion.Normal` | 150 ms | Menus, tooltips, tabs |
| `Motion.Slow` | 240 ms | Panels, page entrances |
| `Motion.Dialog` | 160 ms | Dialogs and the command palette (scale + fade) |
| `Motion.Shimmer` | 1.6 s | One pass of the progress bar's shimmer |
| `Motion.Glow` | 24 s | One leg of the welcome glow's drift (ambient) |
| `Easing.Standard` | KeySpline `0.2,0 0,1` | Enter (cubic-bezier(0.2, 0, 0, 1)) |
| `Easing.Exit` | KeySpline `0.3,0 1,1` | Exit, 30 % shorter than the enter |

The values live in `Theming/MotionTokens.cs` (the curves as `CubicBezierEase`); `Theming/Motion.xaml`
exposes them to templates, which animate state changes through visual states (see
[architecture.md](architecture.md#theming)).

- Subtle and fast, with three signature moments: command palette and dialogs (scale 0.97 → 1 +
  fade, 160 ms), the Gemini-style shimmer on long loads, and the slow welcome glow.
- Nothing above 300 ms except ambient effects. No bounces, no springs.
- **Reduced motion is always respected:** when `SystemParameters.ClientAreaAnimation` is false,
  every duration becomes 0 and the shimmer and glow are off.

## 13. Text and tone

- English first; Spanish once the UI settles (strings are already in `Strings.resx`).
- Friendly and clear ("Couldn't connect. Check the server name."), sentence case. Errors say what
  happened and what to do; Firebird's technical message (SQLCODE / GDSCODE) goes in "Details",
  copyable. No exclamation marks, no "Oops".

## 14. Features that come with the design

- **Connection colours** (like DataGrip): shown in the title bar chip, the status bar and as a
  thin line on that connection's tabs. A **"Production"** option adds a warning chip and asks for
  confirmation before Commit.
- **Preferences** for theme (Merlot / Linen / Follow Windows), density, ligatures, zebra rows and
  the folded menu.

## 15. Website

- **Theme:** the same Merlot, generated from the same `design-tokens.json`. Dark only at first;
  Linen through `prefers-color-scheme` later.
- **Type:** Inter Display for headlines, Inter for text, JetBrains Mono for SQL snippets, all
  self-hosted (no Google Fonts, for privacy and speed). Scale: body 17 px, lead 21, H3 28, H2 44,
  hero 72–96 (clamp by width), weight 500, tracking −3 % on the hero. Line length 60–70
  characters.
- **Composition** (editorial, Bending Spoons / OpenAI): 128–160 px sections, content centred at
  max 1200 px, one idea per section: huge headline, one sentence, one screenshot.
  - Hero: headline, subtitle, two pill buttons (Download for Windows, View on GitHub) and a large
    app screenshot inside an island with the burgundy glow behind it (the only gradient).
  - Three or four feature sections: explorer, data grid, SQL editor, comparer, each with a
    screenshot or a short looping video.
  - A licence section: "Free for non-commercial use" with a link to the commercial licence
    (the project is source-available under PolyForm Noncommercial, not open source), plus links
    to the repo and the roadmap.
  - Minimal footer.
- **Components:** pill buttons (accent primary, tonal secondary). Feature cards on
  `Surface.Panel`, 16 px corners, no border. Sticky translucent navigation bar (canvas at 72 % +
  backdrop blur), 64 px, with a `Border.Subtle` bottom border that appears on scroll.
- **Motion:** reveal on scroll (12 px up + fade, 400 ms, `Easing.Standard`, once per element),
  slow hero glow, light parallax on screenshots (max 24 px). All off with
  `prefers-reduced-motion`.
- **Images:** real Merlot screenshots at 2x in WebP or AVIF. No generic illustrations or stock
  photos.

## 16. Single source of truth

`Theming/design-tokens.json` generates the XAML palettes and `Metrics.xaml` in `Theming/` (done,
section 4) and later the website's CSS, so the app and the site never drift apart.
