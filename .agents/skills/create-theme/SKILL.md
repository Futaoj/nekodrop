---
name: create-theme
description: Design, port, validate, and visually verify a custom or built-in `.nekotheme` theme for nekodrop (Windows WPF client). Use when a user wants to create a new theme, adapt an existing color scheme (e.g. Catppuccin, Nord, Tokyo Night, Gruvbox, Rose Pine, retro/manga/glass styles) or screenshot into a `.nekotheme` file, add a built-in theme to `app/client/Themes/`, or debug theme contrast, tokens, and drag-to-install packaging.
---

# Create or adapt a theme for nekodrop

nekodrop loads **both built-in themes and user-installed custom themes** through one unified `.nekotheme` JSON interface (`schemaVersion: 1`) in [`app/client/Theme.cs`](../../../app/client/Theme.cs). Built-in themes live in [`app/client/Themes/`](../../../app/client/Themes/) (`system`, `colourful`, `blue`, `indigo`, `teal`, `rose`, `ink`, `comic`) and serve as live reference examples.

Users install any custom `.nekotheme` file simply by dragging it into **Settings → General** (applies immediately) or onto the main/Finder window (asks to confirm, then installs to `%LocalAppData%\nekodrop\themes\<id>.nekotheme`).

Read [token-reference.md](references/token-reference.md) for the complete token catalog, complex brush syntax, metrics, and starter templates. See also [`docs/THEMES.md`](../../../docs/THEMES.md).

## 1. Choose the base architecture

Pick the structural foundation before picking colors:

| Choice | Options | Guidance |
|---|---|---|
| `base` | `"fluent"` \| `"framed"` | `"fluent"` uses standard Windows 11 soft controls (`Styles.xaml`). `"framed"` overlays `SkinManga.xaml` (crisp outlined buttons, segmented pills, 2–3 px solid bottom ink step on cards/popups). |
| `mode` | `"auto"` \| `"light"` \| `"dark"` | `"auto"` follows Windows dark/light mode and applies `light` or `dark` token maps. `"light"` / `"dark"` pins the theme to one polarity (e.g. paper/ink themes or dedicated dark palettes). |
| `backdrop` | `"mica"` \| `"solid"` | Defaults to `"mica"` for `"fluent"` and `"solid"` for `"framed"`. Set `"solid"` for rich custom window backgrounds so Windows Mica wallpaper tint does not wash out the palette. |
| `brandMark` | `"airdrop"` \| `"cat"` | Defaults to `"airdrop"` for `"fluent"` and `"cat"` for `"framed"`. Note that `CatMark` uses dark ink fur, so keep `DialogSurface` / `AccentSubtle` light enough behind it when using `"cat"`. |
| `shadowScale` | `0.0` – `2.0` | `1.0` keeps soft drop shadows; `0.0` turns off blurry shadows for crisp flat/comic/retro borders. |
| `skinStep` | `true` \| `false` | Controls `SkinOnly` decorative layers (hard bottom card step, top color stripe, halftone overlay). |

## 2. Map colors with contrast and hierarchy

1. **Choose a valid unique `id`**: 1–48 lowercase ASCII characters matching `^[a-z0-9][a-z0-9_-]{0,47}$`. Built-in IDs (`""`, `system`, `auto`, `default`, `colourful`, `blue`, `indigo`, `teal`, `rose`, `ink`, `comic`) are reserved for built-in themes and rejected for external `.nekotheme` files.
2. **Define core surfaces & text first**: `Window`, `Card`, `CardHover`, `DialogSurface`, `RadarBg`, `Text`, `Text2`, `Text3`, `Border`, `BorderStrong`.
   - Keep `DialogSurface` **opaque** (no alpha) so modal warning/confirm cards and context menus never let background text bleed through.
   - Maintain readable contrast: `Text` on `Card`/`DialogSurface`/`Window` >= 7:1 (or >= 4.5:1 minimum), `Text2` >= 4.5:1, and `OnAccent` on `Accent` >= 4.5:1.
3. **Define semantic states**: `Accent`, `OnAccent`, `AccentSubtle`, `Success`, `SuccessBg`, `Warn`, `WarnBg`, `Error`, `ErrorBg`, `Sending`, `Asking`, `AskingBg`, `AskDisc`, `SendDisc`.
   - Use `@Token` or `@Token:0.18` references to derive subtle borders and translucent tints without duplicating hex values.
   - Rely on `Theme.cs` auto-propagation for alias keys (`AccentText`, `TextSecondary`, `CardStroke`, `Divider`, `DropWell`, `Caution`, `Critical`, `MicaSolid`, `FloatCardBg`) unless the design specifically needs them to diverge.
4. **Add expressive details (optional)**:
   - `RadarBg`: solid color or `{ "type": "linear", "from": "#...", "to": "#...", "start": [0,0], "end": [1,1] }`.
   - `Stripe` (top 3 px bar when `skinStep: true`): solid color or `{ "type": "bands", "stops": [...] }`.
   - `Halftone` (subtle radar texture when `skinStep: true`): `{ "type": "dots", "color": "@Accent:0.25", "spacing": 6, "radius": 1 }`.
   - `swatch`: hex color, `["#hex1", "#hex2", ...]` multi-band shorthand, `{ "light": "...", "dark": "..." }`, or a `linear`/`bands` brush.
   - `relayPalette`: 4 distinct readable colors for Settings → Relay flow arrows (`["@Accent", "#...", "#...", "#..."]`).
   - `metrics`: border widths (`skinLine`, `skinCardBorder`, `skinStroke`, `skinOutline`, `skinOutlineStroke`) and optional `uiFont` (prepended safely ahead of Windows system CJK fallbacks).

## 3. Author the `.nekotheme` file

* **For a user-installable custom theme**: save as `<id>.nekotheme` (UTF-8 JSON without BOM, <= 256 KB).
* **For a built-in theme PR**: place in `app/client/Themes/<id>.nekotheme`, set an explicit `order`, update `Theme.cs` `ReservedIds` if needed, and extend `app/client/ThemeSelfTest.cs`.

Never emit XAML or executable scripts inside theme files; `.nekotheme` is strictly data-driven JSON.

## 4. Validate and visually verify

From the repository root on Windows (with .NET 8 SDK):

```powershell
dotnet build .\app\client\NekoDrop.csproj -c Release
$exe = ".\app\client\bin\Release\net8.0-windows10.0.19041.0\win-x64\nekodrop.exe"

# 1. Offline schema + full 60+ token resolution check (both light and dark)
& $exe --validate-theme .\path\to\my-theme.nekotheme

# 2. Core theme engine regression tests
& $exe --theme-selftest

# 3. Render every window off-screen with the new theme for visual inspection
& $exe --snapshot .\build\theme-preview --theme .\path\to\my-theme.nekotheme --lang zh
# For mode:"auto" themes, render both polarities:
& $exe --snapshot .\build\theme-preview-light --theme .\path\to\my-theme.nekotheme --light --lang zh
& $exe --snapshot .\build\theme-preview-dark  --theme .\path\to\my-theme.nekotheme --dark  --lang zh
```

Inspect the rendered PNGs in `.\build\theme-preview` — especially:
* `main.png` (radar background, device discs, incoming request bubble, status pill, bottom bar)
* `settings.png` (swatches, toggles, combo boxes, cards, relay flow)
* `finder.png` (Finder-style grid tiles & traffic lights)
* `confirm.png` & `warning.png` (modal readability, icon triangle/folder contrast, top bar)
* `drag-float-staged.png`, `tray.png`, `wifi.png`, `send.png`, `history.png`

Fix any low-contrast labels, invisible hover states, or clashing dialog badges, then re-run `--validate-theme` and `--snapshot`.

## 5. Deliver to the user

* Give the user the ready-to-install `<id>.nekotheme` file path and tell them they can drag it directly onto nekodrop (**Settings → General** applies immediately; Main/Finder window prompts to install) or use **Import theme…**.
* Confirm `--validate-theme` passed and summarize any visual adjustments verified from the snapshots.
