# Updates and release channels

[简体中文](Release-Channels) · English

## Two channels

| Channel | What it is | Who it's for |
|---|---|---|
| **Stable** (marked Latest on GitHub) | A version that's been proven for a while and locked in. See the [latest stable release](https://github.com/zheznanohana/nekodrop/releases/latest) for the current one | People who just want it to work |
| **Preview** (marked Pre-release on GitHub) | Built and released as fixes land: newest fixes and features, and possibly new problems | People waiting on a specific bug fix; people who want to help test |

Many fixes appear in a preview first. If a developer says in an issue that a version fixes it and that version is still a preview, you need the preview channel to get it. The same goes for "since v2.7.x" in this wiki: anything newer than the current stable release needs a preview.

What changed in each version is in the [changelog](https://github.com/zheznanohana/nekodrop/blob/main/CHANGELOG.md); each heading says Stable / 稳定版 or Preview / 预览版.

The GitHub Releases page keeps the latest 4 previews and every stable release from v2.8.0 on; older versions remain available as Git tags.

## Choosing

In **Settings → About & updates**:

- **Include preview releases**: **on by default**, so you get previews too. Turn it off to get stable releases only.
- **Check for updates automatically**: on by default. Turn it off to stop automatic checks.
- **Check now**: check once by hand.
- **Update download source**: **Automatic** (GitHub first, then two mirrors in turn), **GitHub**, **Mirror 1** or **Mirror 2**. Pick a mirror if GitHub downloads are slow. Mirrors only carry the installer; the SHA-256 it's checked against always comes from GitHub.
- **Delete the installer after installation**: on by default; removes the downloaded installer only after a successful install; it's kept after a failure or cancel so you can retry.
- **After an update**: open the **Main panel**, or start in the **Tray** only.

## How automatic updates work

- About a minute after nekodrop starts it checks GitHub for a new version, then every 6 hours. It uses the Windows system proxy; if `api.github.com` is unreachable or rate-limited, it falls back to GitHub's web pages.
- A new version shows a notification such as "Update available: v2.7.x" or "Preview available: v2.7.x".
- Click **Update**: the installer downloads (showing its speed) → it's checked against the SHA-256 GitHub publishes → the installer runs (Windows asks for administrator rights).
- **It never installs without you knowing.** Click **Later** and nothing is installed.
- AirDrop restarts for a moment during the update; you don't need to uninstall the old version first.

## When an automatic update fails

- The download is slow or breaks off: set **Update download source** to Mirror 1 or Mirror 2 and try again.
- "GitHub API rate-limited" or "automatic check failed": usually a proxy or shared network using up GitHub's quota. Try later, or click **Open Releases** and install by hand.
- Manual update: download the new `nekodrop-<version>-setup.exe` from [Releases](https://github.com/zheznanohana/nekodrop/releases) and run it over the existing install.

## Installer signing

Release installers are signed by [SignPath Foundation](https://signpath.org), with a test certificate until the real one arrives. Until then Windows SmartScreen may still warn; click **More info → Run anyway**. All binaries are built from the open-source repository.
