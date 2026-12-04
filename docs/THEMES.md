# Custom & Built-in Theme Packs (`.nekotheme` v2)

Every theme in nekodrop — **all 9 built-in themes** (`system`, `colourful`, `blue`, `indigo`, `teal`, `rose`, `ink`, `comic`, **`macos`**) and every user-installed theme — runs through the same **Theme Pack v2** engine ([`app/client/Theme.cs`](../app/client/Theme.cs) + [`app/client/ThemeXamlSandbox.cs`](../app/client/ThemeXamlSandbox.cs)).

## Installing a theme

1. **Drag and drop**:
   - Drag any `.nekotheme` file (single JSON or ZIP theme pack) into **Settings → General** — nekodrop validates, installs, and applies it immediately.
   - Or drag it onto the **main panel** or **Finder window** background — nekodrop prompts to confirm before installing. (Dropping onto a peer device still sends the file normally.)
2. **Import & manage**:
   - Use **Import theme…** and **Themes folder** (`%LocalAppData%\nekodrop\themes\`) in **Settings → General**, or right-click / click **Remove theme** on any custom swatch.

## What a `.nekotheme` pack can customize

A `.nekotheme` file can be either a **single UTF-8 JSON file** (<= 256 KB) or a **ZIP archive renamed to `.nekotheme`** (<= 16 MB):

```
my-theme.nekotheme (ZIP)
├── theme.json            # Manifest: colors, light/dark modes, chrome, geometry, art slots
├── styles.xaml           # Optional sandboxed WPF ResourceDictionary overriding ANY control or menu
├── assets/               # Optional PNG/JPG/WEBP/GIF/BMP/ICO art (backgrounds, logos, hub, device icons)
└── fonts/                # Optional .ttf / .otf fonts
```

- **Window chrome (`chrome`)**: `titleBar` (`"windows"` | `"macos"` traffic lights), `backdrop` (`"mica"` | `"acrylic"` frosted blur | `"tabbed"` | `"solid"`), `corners` (`"round"` | `"roundSmall"` | `"square"`).
- **Parametric geometry (`geometry`)**: corner radii (`cardRadius`, `buttonRadius`, `dialogRadius`, `popupRadius`, `inputRadius`, `segmentRadius`, `menuItemRadius`) and paddings/borders.
- **Custom art slots (`art`) & image brushes**: replace the brand mark, radar hub icon, per-device icons (`phone`, `tablet`, `laptop`, `desktop`, `default`), window background, and radar artwork via `asset://...`.
- **Sandboxed `styles.xaml`**: override any control or menu style (`WinCard`, `WinButton`, `WinPrimary`, `WinToggle`, `Pivot`, `Segment`, `SegmentBox`, `ModeCard`, `WinTextBox`, `WinCombo`, `WinContextMenu`, `WinMenuItem`, `TrayMenuPanel`, `TrayMenuItem`, `AskBubble`, `ScrollBar`, `MacTrafficDot`). A strict XML AST whitelist blocks XAML RCE gadgets, external URIs, DTDs, and arbitrary CLR namespaces.

## Authoring with AI or CLI

Invoke the repo's **`create-theme`** skill (`.agents/skills/create-theme/SKILL.md`), check the full token & template guide in [`.agents/skills/create-theme/references/token-reference.md`](../.agents/skills/create-theme/references/token-reference.md), or inspect the built-in reference packs in [`app/client/Themes/`](../app/client/Themes/) (especially `macos.nekotheme` + `macos.styles.xaml`).

```powershell
# Validate JSON/ZIP structure, assets, XAML sandbox, and all 70+ tokens (light + dark)
nekodrop.exe --validate-theme .\my-theme.nekotheme

# Render off-screen PNG snapshots of all 35 UI states with your theme
nekodrop.exe --snapshot .\preview --theme .\my-theme.nekotheme --lang zh
```
