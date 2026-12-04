# Custom & Built-in Themes (`.nekotheme`)

Starting with the unified theme engine, **every theme in nekodrop** — including the built-in accents (`system`, `colourful`, `blue`, `indigo`, `teal`, `rose`), the built-in manga skins (`ink`, `comic`), and custom user-created themes — uses the same data-driven `.nekotheme` JSON format (`schemaVersion: 1`).

## Installing a theme

1. **Drag and drop**:
   - Drag any `.nekotheme` (or `.nekotheme.json`) file into **Settings → General** — nekodrop validates, installs, and applies it immediately.
   - Or drag a `.nekotheme` file onto the **main panel** or **Finder window** background — nekodrop will ask to confirm before installing and applying it. (Dropping a `.nekotheme` file directly onto a peer device still sends it as a normal file.)
2. **Import button**:
   - Open **Settings → General → Accent colour / Theme** and click **Import theme…**.
3. **Managing installed themes**:
   - Installed themes are saved in `%LocalAppData%\nekodrop\themes\<id>.nekotheme`.
   - Click **Themes folder** to open that folder directly, or select/right-click any custom theme swatch to remove it.

## Creating your own theme

A `.nekotheme` file is a plain UTF-8 JSON file (up to 256 KB; no XAML or executable code). You can inspect the built-in manifests in [`app/client/Themes/`](../app/client/Themes/) or read the full token catalog and starter templates in [`.agents/skills/create-theme/references/token-reference.md`](../.agents/skills/create-theme/references/token-reference.md).

If you are using an AI coding agent (Claude Code, Codex, Antigravity, etc.) on a nekodrop checkout, invoke the built-in **`create-theme`** skill (`.agents/skills/create-theme/SKILL.md`) to generate, validate, and screenshot-verify a new theme automatically.

### CLI validation & visual preview

```powershell
# Validate schema, IDs, brushes, and all 60+ resolved tokens (light + dark)
nekodrop.exe --validate-theme .\my-theme.nekotheme

# Render off-screen PNG snapshots of every window with your theme
nekodrop.exe --snapshot .\preview --theme .\my-theme.nekotheme --lang zh
```
