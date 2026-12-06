# Uninstall and restore Windows Wi-Fi

[简体中文](Uninstall-and-Restore-Wi-Fi) · English

There are three levels of giving the card back to Windows, from lightest to heaviest:

| What you want | How | Is nekodrop still there? |
|---|---|---|
| Use Windows' Wi-Fi for a while | Tray → **Wi-Fi and AirDrop** → **Pause AirDrop** (or **Take the card when sharing**) | Yes; switch back any time |
| Something's wrong; force the card back to Windows | Start menu → **nekodrop - restore Windows Wi-Fi** | Yes, but its service is turned off |
| Remove nekodrop completely | Windows Settings → Apps → nekodrop → Uninstall | No |

## Pause AirDrop (lightest)

Tray → **Wi-Fi and AirDrop** → **Pause AirDrop**. The card goes back to the vendor driver, Windows reconnects to Wi-Fi itself, and devices nearby can't see you. Switch back when you want AirDrop again.

## One-click restore: nekodrop - restore Windows Wi-Fi

Use it when: you've lost internet, the Wi-Fi icon won't come back, nekodrop is stuck or crashed, the radio won't start, or you simply want to get back to "as if nekodrop weren't installed" right now.

**How to run it**: Start menu → **nekodrop - restore Windows Wi-Fi** (asks for administrator rights). Or double-click `restore.cmd` in `C:\Program Files\nekodrop`.

**What it does** (whatever state nekodrop left the card in):

1. Stops nekodrop and sets its service not to start automatically (otherwise the service would take the card again);
2. Binds the card to its original vendor driver (Intel / MediaTek / Realtek);
3. Removes nekodrop's driver packages from the driver store;
4. Adds back saved Wi-Fi networks Windows lost, from nekodrop's backup;
5. Turns off the nekodrop virtual adapter and makes sure Windows' WLAN service is running.

**Good to know**:

- It's a standalone script: **it works even if nekodrop's install folder is broken**. It also works in Windows Safe Mode ([#72](https://github.com/zheznanohana/nekodrop/issues/72)).
- It **doesn't uninstall nekodrop**. To use it again, rerun the installer, then set **nekodrop AirDrop** to **Automatic** and start it in Windows Services.
- Log: `C:\ProgramData\nekodrop\restore.log`.

**Still no Wi-Fi after restoring?** Restart the PC first. If it's still missing, the vendor's original driver package may not be on the PC; reinstall the Wi-Fi driver from your PC maker's website or Windows Update (for Intel cards, intel.com too). Then open an issue with `restore.log` and a [diagnostic report](Diagnostics-and-Feedback-en).

## Uninstalling

Use **Windows Settings → Apps → nekodrop → Uninstall**, or run `uninstall.ps1` in the install folder.

Uninstalling **first gives the card back to the vendor driver**, then removes the background service, driver package, certificate trust, firewall rules, nekodrop virtual adapter, settings and program files.

- **Files you received are not deleted**; they stay where they were saved (`Downloads\nekodrop` by default).
- A failing step doesn't stop the others; failures are logged to `%ProgramData%\nekodrop-uninstall.log`.
- After uninstalling, Windows' own Wi-Fi works normally.

## Common questions

**Do I have to retype my Wi-Fi password after restoring or uninstalling?** Usually not. In earlier versions Windows sometimes rejected the password nekodrop put back; that's fixed ([#157](https://github.com/zheznanohana/nekodrop/issues/157)). Enterprise / campus (802.1X) sign-ins are kept too since v2.7.12 ([#334](https://github.com/zheznanohana/nekodrop/issues/334)).

**Can restoring damage the card?** No. nekodrop only changes which driver the card uses; restoring switches it back.

**What happens if I reinstall?** The installer reinstalls the driver. If the recovery script disabled the service, enable and start it in Windows Services.
