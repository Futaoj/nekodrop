# nekodrop `.nekotheme` Schema v1 & Token Reference

All built-in themes (`app/client/Themes/*.nekotheme`) and custom user themes (`%LocalAppData%\nekodrop\themes\*.nekotheme`) use this exact schema.

## Top-level fields

| Field | Type | Required | Default | Notes |
|---|---|---|---|---|
| `schemaVersion` | integer | Yes | — | Must be `1`. |
| `id` | string | Yes | — | Custom themes: `^[a-z0-9][a-z0-9_-]{0,47}$`, must not collide with built-in IDs (`""`, `system`, `auto`, `default`, `colourful`, `blue`, `indigo`, `teal`, `rose`, `ink`, `comic`). |
| `name` | string or `{ "zh": ..., "en": ... }` | Yes | — | Display name shown in Settings tooltips and install prompts. |
| `description` | string or localized map | No | `""` | Short description shown in tooltip. |
| `author` | string | No | `""` | Creator credit shown in tooltip for custom themes. |
| `version` | string | No | `""` | Theme version string (e.g. `"1.0.0"`). |
| `base` | `"fluent"` \| `"framed"` | No | `"fluent"` | `"framed"` (alias `"manga"`) activates `SkinManga.xaml` control templates. |
| `mode` | `"auto"` \| `"light"` \| `"dark"` | No | `"auto"` | `"auto"` follows Windows theme and selects `light` or `dark` overrides. |
| `backdrop` | `"mica"` \| `"solid"` | No | `"mica"` (fluent) / `"solid"` (framed) | `"solid"` disables Windows 11 Mica tint and paints `Window` directly. |
| `colourful` | boolean | No | `false` | Enables amber/red semantic state colors on the fluent base. |
| `brandMark` | `"airdrop"` \| `"cat"` | No | `"airdrop"` (fluent) / `"cat"` (framed) | Switches radar hub, send header, drag float, and tray brand mark. |
| `shadowScale` | number (`0..2`) | No | `1.0` (fluent) / `0.0` (framed) | Multiplier for card/popup drop shadows. |
| `dialogAccentBar` | boolean | No | `true` (fluent) / `false` (framed) | Shows the 4 px gradient top bar on Warning/Confirm dialogs. |
| `skinStep` | boolean | No | `false` (fluent) / `true` (framed) | Controls `SkinOnly` visibility (hard ink bottom steps, top stripe, halftone layer). |
| `framedCards` | boolean | No | `false` (fluent) / `true` (framed) | Uses `Frame` border on highlighted cards and bolds relay diagram labels. |
| `listRowRadius` | number (`0..24`) | No | `7.0` (fluent) / `8.5` (framed) | Corner radius for outer card list rows (`WifiWindow`). |
| `accent` | object | No | system accent | `{ "system": true }` or `{ "light": "#...", "dark": "#...", "lightOn": "#...", "darkOn": "#..." }`. |
| `swatch` | string \| string[] \| object | No | derived from `Accent` | Preview swatch dot in Settings (hex, hex array for equal bands, `{light, dark}`, `linear`, or `bands`). |
| `metrics` | object | No | base defaults | `skinLine`, `skinCardBorder`, `skinStroke` (`0..8`), `skinOutline`, `skinOutlineStroke` (`0..8`), `uiFont`. Thicknesses accept a number (`1.5`) or `"L,T,R,B"` (`"1.25,1.25,1.25,3.25"`). |
| `colors` | object | No | `{}` | Token overrides applied regardless of light/dark. |
| `light` | object | No | `{}` | Token overrides applied only in light mode. |
| `dark` | object | No | `{}` | Token overrides applied only in dark mode. |
| `relayPalette` | string[4] | No | fluent defaults | Four hex or `@Token` colors for `RelayColor1`..`RelayColor4`. |

## Color & brush value syntax

* **Hex color**: `"#RGB"`, `"#ARGB"`, `"#RRGGBB"`, `"#AARRGGBB"`, or `"transparent"`.
* **Token reference**: `"@Accent"` or `"@Text:0.16"` (references another solid token with optional `0..1` alpha; resolved after literal overrides).
* **Linear gradient** (valid for any brush token such as `RadarBg`, `Stripe`, `Window`):
  ```json
  { "type": "linear", "from": "#FFF4D6", "to": "#DCE8FF", "start": [0, 0], "end": [1, 1] }
  ```
  Or multi-stop:
  ```json
  {
    "type": "linear",
    "start": [0, 0],
    "end": [1, 1],
    "stops": [
      { "color": "#0067C0", "offset": 0.0 },
      { "color": "#C42B1C", "offset": 1.0 }
    ]
  }
  ```
* **Flat color bands**:
  ```json
  {
    "type": "bands",
    "stops": [
      { "color": "#E5383B", "end": 0.28 },
      { "color": "#F4B740", "end": 0.50 },
      { "color": "#2F6FED", "end": 1.0 }
    ]
  }
  ```
* **Halftone dot pattern**:
  ```json
  { "type": "dots", "color": "@Accent:0.30", "spacing": 6, "radius": 1 }
  ```

## Complete semantic token catalog

### Core surfaces & text
| Token | Role | Auto-propagates to (when omitted) |
|---|---|---|
| `Window` | Solid window background | `MicaSolid`, `Mica` (if solid), `FloatCardBg` |
| `Mica` / `MicaSolid` / `MicaAlt` | Panel & layered backdrop fills | `FloatPillBg` (if framed) |
| `Card` | Settings/list/device cards | `DropWell`, `TrayOpenItemBg` (if fluent) |
| `CardHover` | Hovered cards, buttons, menu items | — |
| `DialogSurface` | **Opaque** fill for popups, modals, menus, inputs | `FloatPillBg` (if fluent) |
| `RadarBg` | Main radar canvas background (supports gradient) | — |
| `Text` | Primary foreground text | — |
| `Text2` | Secondary descriptions & metadata | `TextSecondary` |
| `Text3` | Muted captions, timestamps, disabled labels | — |
| `Border` | Hairline rules & card borders | `CardStroke`, `Divider`, `Frame` (if fluent) |
| `BorderStrong` | Focused/prominent outlines | `Frame` & `BubbleFrame` (if framed) |

### Accent & transfer state tokens
| Token | Role | Auto-propagates to (when omitted) |
|---|---|---|
| `Accent` | Primary buttons, active indicators, focus rings | `AccentText`, `AccentSubtle`, `Sending`, `Asking`, `AskingBg`, `BubbleFrame` (fluent), `ConfirmPillBg`, `ConfirmPillFg`, `RelayColor1` |
| `OnAccent` | Foreground text/icons drawn on `Accent` | — |
| `AccentSubtle` | Tinted pills, selected cards, hover discs | — |
| `Success` / `SuccessBg` | Completed transfer, connected state, toggle on (framed) | `SuccessBg` |
| `Warn` / `WarnBg` | Caution badges, standby/warning text | `Caution` |
| `Error` / `ErrorBg` | Errors & failures | `Critical` |
| `Declined` / `Failed` / `FailedText` | Declined or failed peer transfer ring & text | — |
| `Sending` / `SendDisc` | Active outgoing transfer ring & disc fill | — |
| `Asking` / `AskingBg` / `AskDisc` | Incoming transfer request accent, pill & disc | — |

### Framed chrome, dialogs & special surfaces
| Token | Role |
|---|---|
| `Frame` / `BubbleFrame` | Ink outline around cards, buttons, radar & request bubbles |
| `Halftone` | Repeating dot pattern overlay (visible when `skinStep: true`) |
| `Stripe` | 3 px top decorative bar (visible when `skinStep: true`) |
| `WarnPillBg`, `WarnPillFg`, `WarnIconBg`, `WarnGlyphFill`, `WarnGlyphStroke`, `WarnBadgeFill`, `WarnBadgeGlyph` | `WarningWindow` badge & folder warning vector |
| `ConfirmPillBg`, `ConfirmPillFg`, `ConfirmTriangleFill`, `ConfirmTriangleStroke`, `ConfirmTriangleGlyph` | `ConfirmWindow` badge & warning triangle vector |
| `TrayOpenItemBg` | Highlight fill for primary "Open nekodrop" row in `TrayMenu` |
| `FloatPillBg`, `FloatCardBg` | Surface fills for `DragFloatWindow` collapsed pill & expanded card |
| `RelayColor1`..`RelayColor4` | Destination arrows & borders in Settings → Relay flow diagram |

## Starter templates

### 1. Minimal dual-mode Fluent theme (dark + light)
```json
{
  "schemaVersion": 1,
  "id": "nord-frost",
  "name": { "zh": "北欧冰霜 · Nord", "en": "Nord Frost" },
  "description": { "zh": "柔和极光青与深蓝灰表面", "en": "Arctic frost accent on Polar Night / Snow Storm surfaces" },
  "author": "your-name",
  "version": "1.0.0",
  "base": "fluent",
  "mode": "auto",
  "backdrop": "solid",
  "swatch": ["#5E81AC", "#88C0D0", "#2E3440"],
  "accent": {
    "light": "#5E81AC",
    "dark": "#88C0D0",
    "lightOn": "#FFFFFF",
    "darkOn": "#1E222A"
  },
  "light": {
    "Window": "#ECEFF4",
    "Card": "#F8FAFC",
    "CardHover": "#FFFFFF",
    "DialogSurface": "#FFFFFF",
    "Text": "#2E3440",
    "Text2": "#4C566A",
    "Text3": "#7B88A1"
  },
  "dark": {
    "Window": "#242933",
    "Card": "#2E3440",
    "CardHover": "#3B4252",
    "DialogSurface": "#2E3440",
    "Text": "#ECEFF4",
    "Text2": "#D8DEE9",
    "Text3": "#9BA6BC",
    "Border": "#26ECEFF4",
    "BorderStrong": "#40ECEFF4"
  }
}
```

### 2. Crisp framed theme (custom paper/ink style)
```json
{
  "schemaVersion": 1,
  "id": "matcha-zine",
  "name": { "zh": "抹茶手账 · Matcha", "en": "Matcha Zine" },
  "author": "your-name",
  "version": "1.0.0",
  "base": "framed",
  "mode": "light",
  "backdrop": "solid",
  "brandMark": "cat",
  "shadowScale": 0.0,
  "swatch": ["#4A7C59", "#E9F1E4", "#233329"],
  "colors": {
    "Accent": "#4A7C59",
    "OnAccent": "#FFFFFF",
    "Window": "#F2F6EE",
    "MicaSolid": "#FAFDF7",
    "Card": "#FAFDF7",
    "CardHover": "#EBF3E6",
    "DialogSurface": "#FFFFFF",
    "RadarBg": { "type": "linear", "from": "#EDF6E5", "to": "#FBF7E9", "start": [0, 0], "end": [1, 1] },
    "Text": "#233329",
    "Text2": "#4B6353",
    "Text3": "#7C9384",
    "Border": "@Text:0.16",
    "BorderStrong": "#233329",
    "Frame": "#233329",
    "Halftone": { "type": "dots", "color": "@Accent:0.28", "spacing": 6, "radius": 1 },
    "Stripe": {
      "type": "bands",
      "stops": [
        { "color": "#4A7C59", "end": 0.45 },
        { "color": "#D4A33A", "end": 0.78 },
        { "color": "#233329", "end": 1.0 }
      ]
    }
  }
}
```
