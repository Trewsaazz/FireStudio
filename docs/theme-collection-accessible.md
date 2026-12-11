# FireStudio — 15 Additional Accessible Themes

> **Status: not implemented yet** (roadmap, "Theme collection", step 6). Part one, already shipped:
> [theme-collection.md](theme-collection.md). Map these token names onto the real palette keys as
> [theme.md](theme.md#4-palettes) describes; each theme becomes an entry in
> `src/FireStudio.App/Theming/design-tokens.json`.

15 additional themes for FireStudio, designed to expand the existing theme collection without replacing Merlot, Linen or the previously proposed themes.

The collection contains **8 dark themes and 7 light themes**. Each theme uses the same token structure so it can be added to the existing theme system without creating separate component styles.

## Accessibility rules

All supplied text combinations were checked using the WCAG relative-luminance contrast calculation.

- `TextPrimary`, `TextSecondary` and `TextMuted` achieve at least **4.5:1** against `Background`, `Surface`, `SurfaceElevated` and `AccentSoft`.
- `AccentText` achieves at least **4.5:1** against those same surfaces. Use it for links, accent-coloured text and icons on normal surfaces.
- `AccentForeground` achieves at least **4.5:1** against both `Accent` and `AccentHover`. Use it for text and icons inside filled accent controls.
- `AccentSoft` is a subtle selection surface; use `TextPrimary` on it.
- `Border` is a decorative/separation token, not a text colour. Keep keyboard focus visible with `FocusRing`.

**Important implementation rule:** never assume that accent-filled controls should always use white text. Always pair `Accent`/`AccentHover` with that theme's `AccentForeground`. Likewise, do not use the pastel `Accent` directly for links or text if `AccentText` is provided.

## Token definitions

| Token | Purpose |
|---|---|
| `Background` | Main application background |
| `Surface` | Panels, sidebars and standard containers |
| `SurfaceElevated` | Dialogs, menus, popovers and elevated surfaces |
| `Border` | Subtle separators and component boundaries |
| `TextPrimary` | Main readable content |
| `TextSecondary` | Secondary labels and descriptions |
| `TextMuted` | Tertiary labels; still meets 4.5:1 in this collection |
| `Accent` | Filled primary controls, selected toggles and checked controls |
| `AccentHover` | Hover state for accent-filled controls |
| `AccentForeground` | Text/icons placed inside `Accent` and `AccentHover` fills |
| `AccentText` | Links, accent-coloured text/icons and focus ring on normal surfaces |
| `AccentSoft` | Low-emphasis selected backgrounds and accent-tinted surfaces |
| `FocusRing` | Keyboard focus indicator; use the `AccentText` value |

---

# Dark themes

## 01. Carbon

**Direction:** neutral graphite, cool silver and restrained monochrome. A clean, technical theme for long development sessions.

| Token | HEX |
|---|---|
| `Background` | `#101214` |
| `Surface` | `#181C20` |
| `SurfaceElevated` | `#22272D` |
| `Border` | `#39414A` |
| `TextPrimary` | `#F2F4F7` |
| `TextSecondary` | `#C1C8D0` |
| `TextMuted` | `#A0A9B4` |
| `Accent` | `#E0E6ED` |
| `AccentHover` | `#CDD6E0` |
| `AccentForeground` | `#101820` |
| `AccentText` | `#DCE7F2` |
| `AccentSoft` | `#25303A` |
| `FocusRing` | `#DCE7F2` |

## 02. Crimson

**Direction:** deep charcoal with burgundy undertones and confident crimson-pink accents. Distinct from Merlot: cleaner, redder and less brown.

| Token | HEX |
|---|---|
| `Background` | `#190F13` |
| `Surface` | `#24151B` |
| `SurfaceElevated` | `#311D25` |
| `Border` | `#4C2B36` |
| `TextPrimary` | `#F8EDF0` |
| `TextSecondary` | `#D6BEC5` |
| `TextMuted` | `#BBA1A9` |
| `Accent` | `#F07A91` |
| `AccentHover` | `#DC667F` |
| `AccentForeground` | `#210D14` |
| `AccentText` | `#FF9AAF` |
| `AccentSoft` | `#3A222B` |
| `FocusRing` | `#FF9AAF` |

## 03. Cobalt

**Direction:** deep midnight navy with confident cobalt-blue accents. A focused, high-contrast developer aesthetic.

| Token | HEX |
|---|---|
| `Background` | `#0D1424` |
| `Surface` | `#151F34` |
| `SurfaceElevated` | `#202D46` |
| `Border` | `#324560` |
| `TextPrimary` | `#EEF3FC` |
| `TextSecondary` | `#C1CEE4` |
| `TextMuted` | `#9CACCA` |
| `Accent` | `#79A7FF` |
| `AccentHover` | `#5E91F2` |
| `AccentForeground` | `#0A1830` |
| `AccentText` | `#8EB8FF` |
| `AccentSoft` | `#253854` |
| `FocusRing` | `#8EB8FF` |

## 04. Jade

**Direction:** dark mineral green, jade surfaces and soft mint highlights. Calm and premium without looking like a generic terminal theme.

| Token | HEX |
|---|---|
| `Background` | `#0F1A16` |
| `Surface` | `#172720` |
| `SurfaceElevated` | `#22362C` |
| `Border` | `#355243` |
| `TextPrimary` | `#EAF4ED` |
| `TextSecondary` | `#BED2C4` |
| `TextMuted` | `#A0BCA9` |
| `Accent` | `#91D4AA` |
| `AccentHover` | `#78C695` |
| `AccentForeground` | `#10251A` |
| `AccentText` | `#9CE2B5` |
| `AccentSoft` | `#263D31` |
| `FocusRing` | `#9CE2B5` |

## 05. Orchid

**Direction:** dark aubergine and plum with orchid-lavender highlights. More floral and saturated than the existing Amethyst direction.

| Token | HEX |
|---|---|
| `Background` | `#19121F` |
| `Surface` | `#24192D` |
| `SurfaceElevated` | `#32223E` |
| `Border` | `#4C365A` |
| `TextPrimary` | `#F3ECF6` |
| `TextSecondary` | `#D1C0DA` |
| `TextMuted` | `#B5A0C2` |
| `Accent` | `#D6A7F2` |
| `AccentHover` | `#C58AE6` |
| `AccentForeground` | `#271333` |
| `AccentText` | `#E0B6F5` |
| `AccentSoft` | `#382746` |
| `FocusRing` | `#E0B6F5` |

## 06. Copper

**Direction:** deep espresso charcoal, warm brown surfaces and copper-orange accents. A more industrial, metallic take on a warm dark theme.

| Token | HEX |
|---|---|
| `Background` | `#1C1511` |
| `Surface` | `#291D17` |
| `SurfaceElevated` | `#38271E` |
| `Border` | `#554033` |
| `TextPrimary` | `#F4ECE5` |
| `TextSecondary` | `#D8C6B8` |
| `TextMuted` | `#BCA99A` |
| `Accent` | `#E5A06F` |
| `AccentHover` | `#D88B58` |
| `AccentForeground` | `#2A160A` |
| `AccentText` | `#F0AC7C` |
| `AccentSoft` | `#453025` |
| `FocusRing` | `#F0AC7C` |

## 07. Lagoon

**Direction:** deep blue-green, dark teal surfaces and clear sea-glass accents. Distinct from a conventional navy or cyan theme.

| Token | HEX |
|---|---|
| `Background` | `#0D1A1C` |
| `Surface` | `#142629` |
| `SurfaceElevated` | `#1E363A` |
| `Border` | `#315257` |
| `TextPrimary` | `#E7F3F3` |
| `TextSecondary` | `#BBD3D4` |
| `TextMuted` | `#9CBABC` |
| `Accent` | `#7CD8D0` |
| `AccentHover` | `#5DC6BE` |
| `AccentForeground` | `#0C2928` |
| `AccentText` | `#8CE4DC` |
| `AccentSoft` | `#244044` |
| `FocusRing` | `#8CE4DC` |

## 08. Solar

**Direction:** near-black olive, muted khaki surfaces and luminous saffron. Warm and distinctive without using a conventional gold luxury palette.

| Token | HEX |
|---|---|
| `Background` | `#181710` |
| `Surface` | `#242318` |
| `SurfaceElevated` | `#333122` |
| `Border` | `#504D36` |
| `TextPrimary` | `#F3F0DF` |
| `TextSecondary` | `#D7D1B3` |
| `TextMuted` | `#B7B08E` |
| `Accent` | `#E5D27A` |
| `AccentHover` | `#D8C15E` |
| `AccentForeground` | `#29220B` |
| `AccentText` | `#F0DE8F` |
| `AccentSoft` | `#403B22` |
| `FocusRing` | `#F0DE8F` |

---

# Light themes

## 09. Glacier

**Direction:** cool frost-white, pale blue-grey surfaces and deep glacial blue accents. A crisp light theme with a technical character.

| Token | HEX |
|---|---|
| `Background` | `#F2F7FA` |
| `Surface` | `#EAF1F6` |
| `SurfaceElevated` | `#FFFFFF` |
| `Border` | `#C5D3DE` |
| `TextPrimary` | `#172B3B` |
| `TextSecondary` | `#354B5D` |
| `TextMuted` | `#4C6272` |
| `Accent` | `#245F83` |
| `AccentHover` | `#1C4E6C` |
| `AccentForeground` | `#FFFFFF` |
| `AccentText` | `#205E82` |
| `AccentSoft` | `#DCEAF3` |
| `FocusRing` | `#205E82` |

## 10. Lilac

**Direction:** soft lavender-white with pale lilac surfaces and deep violet accents. Delicate but still restrained and professional.

| Token | HEX |
|---|---|
| `Background` | `#F6F1F8` |
| `Surface` | `#EEE6F2` |
| `SurfaceElevated` | `#FFFCFF` |
| `Border` | `#D5C5DD` |
| `TextPrimary` | `#302039` |
| `TextSecondary` | `#51405B` |
| `TextMuted` | `#65526F` |
| `Accent` | `#694080` |
| `AccentHover` | `#57336D` |
| `AccentForeground` | `#FFFFFF` |
| `AccentText` | `#694080` |
| `AccentSoft` | `#E8DCEF` |
| `FocusRing` | `#694080` |

## 11. Mint

**Direction:** fresh off-white, pale botanical green and deep evergreen accents. Airy and calm, with a stronger green identity than a neutral light theme.

| Token | HEX |
|---|---|
| `Background` | `#F0F7F1` |
| `Surface` | `#E5F0E7` |
| `SurfaceElevated` | `#FFFFFF` |
| `Border` | `#C4D8C7` |
| `TextPrimary` | `#183323` |
| `TextSecondary` | `#365541` |
| `TextMuted` | `#4F6A58` |
| `Accent` | `#286342` |
| `AccentHover` | `#205336` |
| `AccentForeground` | `#FFFFFF` |
| `AccentText` | `#286342` |
| `AccentSoft` | `#DCEDE0` |
| `FocusRing` | `#286342` |

## 12. Coral

**Direction:** warm porcelain, soft peach surfaces and earthy coral-red accents. Warm and energetic without using pale text-on-pastel combinations.

| Token | HEX |
|---|---|
| `Background` | `#FFF4F0` |
| `Surface` | `#FBE9E3` |
| `SurfaceElevated` | `#FFFEFD` |
| `Border` | `#E8C9BE` |
| `TextPrimary` | `#3D241E` |
| `TextSecondary` | `#634238` |
| `TextMuted` | `#765447` |
| `Accent` | `#A13F32` |
| `AccentHover` | `#91372D` |
| `AccentForeground` | `#FFFFFF` |
| `AccentText` | `#A13F32` |
| `AccentSoft` | `#F4DCD5` |
| `FocusRing` | `#A13F32` |

## 13. Butter

**Direction:** creamy ivory, soft butter surfaces and deep ochre accents. Warm and comfortable, without looking beige-heavy.

| Token | HEX |
|---|---|
| `Background` | `#FAF6E9` |
| `Surface` | `#F1EBD8` |
| `SurfaceElevated` | `#FFFDF6` |
| `Border` | `#DCD1B5` |
| `TextPrimary` | `#362D1A` |
| `TextSecondary` | `#5B4B2D` |
| `TextMuted` | `#6D5B3B` |
| `Accent` | `#705414` |
| `AccentHover` | `#5F460F` |
| `AccentForeground` | `#FFFFFF` |
| `AccentText` | `#705414` |
| `AccentSoft` | `#EDE4C7` |
| `FocusRing` | `#705414` |

## 14. Cloud

**Direction:** neutral mist-grey, cool white surfaces and slate-blue accents. A restrained, familiar workspace theme.

| Token | HEX |
|---|---|
| `Background` | `#F3F5F7` |
| `Surface` | `#E9EDF1` |
| `SurfaceElevated` | `#FFFFFF` |
| `Border` | `#CCD4DC` |
| `TextPrimary` | `#202A34` |
| `TextSecondary` | `#3F4E5C` |
| `TextMuted` | `#566573` |
| `Accent` | `#405A73` |
| `AccentHover` | `#344B60` |
| `AccentForeground` | `#FFFFFF` |
| `AccentText` | `#405A73` |
| `AccentSoft` | `#DCE5ED` |
| `FocusRing` | `#405A73` |

## 15. Aqua

**Direction:** pale mineral aqua, cool sea-glass surfaces and deep teal accents. Clean and distinctive without becoming overly saturated.

| Token | HEX |
|---|---|
| `Background` | `#EFF8F7` |
| `Surface` | `#E2F0EF` |
| `SurfaceElevated` | `#FFFFFF` |
| `Border` | `#C3DAD7` |
| `TextPrimary` | `#183433` |
| `TextSecondary` | `#385654` |
| `TextMuted` | `#46615D` |
| `Accent` | `#176C68` |
| `AccentHover` | `#125B58` |
| `AccentForeground` | `#FFFFFF` |
| `AccentText` | `#176C68` |
| `AccentSoft` | `#D7EBE8` |
| `FocusRing` | `#176C68` |

---

# Contrast verification summary

The following values are the minimum measured contrast ratios for each theme across the combinations described in the accessibility rules above. All are above the required **4.5:1** threshold.

| Theme | Minimum regular text | Accent text on surfaces | Accent foreground on fill/hover |
|---|---:|---:|---:|
| Carbon | 5.65:1 | 10.72:1 | 12.18:1 |
| Crimson | 6.08:1 | 7.27:1 | 5.52:1 |
| Cobalt | 5.17:1 | 5.90:1 | 5.74:1 |
| Jade | 5.72:1 | 7.78:1 | 7.92:1 |
| Orchid | 5.67:1 | 7.87:1 | 6.64:1 |
| Copper | 5.45:1 | 6.40:1 | 6.37:1 |
| Lagoon | 5.37:1 | 7.53:1 | 7.54:1 |
| Solar | 5.15:1 | 8.33:1 | 8.82:1 |
| Glacier | 5.19:1 | 5.73:1 | 6.91:1 |
| Lilac | 5.32:1 | 6.02:1 | 7.94:1 |
| Mint | 4.88:1 | 5.83:1 | 7.11:1 |
| Coral | 5.13:1 | 4.90:1 | 6.42:1 |
| Butter | 5.15:1 | 5.57:1 | 7.08:1 |
| Cloud | 4.70:1 | 5.63:1 | 7.17:1 |
| Aqua | 5.41:1 | 5.01:1 | 6.21:1 |

## Implementation notes for FireStudio

1. Add these themes to the existing theme registry; do not create a separate styling system for them.
2. Reuse the same control templates, component styles, typography, spacing and motion tokens already used by Merlot and Linen.
3. Map `Accent` and `AccentHover` to filled primary buttons, checked checkboxes and active toggle fills. Always use `AccentForeground` for their content.
4. Map `AccentText` to links, accent-coloured labels/icons and `FocusRing` on normal surfaces.
5. Use `AccentSoft` for selected rows, selected navigation items and subtle highlighted surfaces. Use `TextPrimary` on top of it.
6. Keep semantic status colours (`Success`, `Warning`, `Error`, `Info`) distinct from the theme accent. Validate their foreground/background contrast separately before reusing them across all themes.
7. Verify every actual WPF control state (default, hover, pressed, checked, selected, disabled, focused) in both dark and light themes. The ratios in this document validate the listed token pairings, not every possible control composition.
8. Do not silently substitute white text on a light accent fill or pastel text on a light surface. Use the paired foreground tokens above.

These palettes are implementation-ready starting points. Before release, validate the rendered WPF controls and any opacity/compositing effects in the actual application.
