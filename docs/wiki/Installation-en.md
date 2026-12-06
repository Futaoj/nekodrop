# Installation

[简体中文](Installation) · English

## Check three things first

1. **Windows**: Windows 10 version 2004 (build 19041) or later, or Windows 11, 64-bit. Older Windows 10 (such as 1903) can't install it, because the driver needs UMDF 2.31, which arrived in 2004. Upgrading to Windows 10 22H2 is recommended ([#154](https://github.com/zheznanohana/nekodrop/issues/154)).
2. **Wi-Fi card**: listed in [Supported cards](Supported-Cards-en). If it isn't, the installer stops at the card step and tells you why.
3. **Bluetooth**: on and working. Without Bluetooth, iPhones will rarely see the PC.

It's a good idea to make a Windows restore point first: search the Start menu for "Create a restore point".

## Steps

1. Open the [Releases page](https://github.com/zheznanohana/nekodrop/releases/latest) and download `nekodrop-<version>-setup.exe`.
2. Run it. If Windows SmartScreen says "Windows protected your PC", click **More info → Run anyway**.
   - The installer is signed by SignPath Foundation, but with a test certificate for now, so the warning still appears. Every binary is built from the open-source repository.
3. Click through the wizard. It needs administrator rights.
4. When it finishes, a **purple cat** appears in the system tray. Click it to open the panel and make sure **Allow receiving** is on.

## What the installer does

Knowing this makes later behaviour easier to understand:

- Copies the program to `C:\Program Files\nekodrop`.
- **On your own PC**, creates a code-signing certificate, uses it to sign and trust the tiny "register proxy" driver, then **deletes the private key straight away**. That certificate can never sign anything else. This is why you don't need to turn off Secure Boot or enable Windows test mode.
- Creates a virtual network adapter named **nekodrop** (TAP-Windows, signed by OpenVPN). In Concurrent mode Windows reaches the internet through it, and treats it as a wired adapter.
- Adds inbound firewall rules: the AirDrop ones allow link-local addresses only (TCP 8771-8779, 18771-18779, 28771-28779 and UDP 5353 for mDNS); the Android Share, Xiaomi Share, LocalSend, Quick Share and Huawei Share ones allow the local subnet only. It also removes old Block rules that stop nekodrop ([#277](https://github.com/zheznanohana/nekodrop/issues/277)).
- Installs and starts the background service **NekoDropService**, which starts with Windows.
- Adds three Start menu shortcuts (together in one **nekodrop** folder since v2.7.8): **nekodrop**, **nekodrop - restore Windows Wi-Fi** (one-click rollback) and **nekodrop - diagnostic report**.

## What happens on first start

The default mode is **Wi-Fi and AirDrop together (recommended)**. On cards that support it:

- nekodrop takes the card from the vendor's driver and **reconnects to the Wi-Fi Windows was on** (it reads the network name and password from Windows; you don't retype them).
- From then on **the Windows taskbar Wi-Fi icon disappears**. That's expected. To change networks, use **Wi-Fi…** in nekodrop's tray menu.
- Your connection drops for a few seconds during the switch.

If your card [supports On demand only](Supported-Cards-en) (BE200, MT7921, MT7927 and all Realtek cards), or the current network is a type Concurrent mode can't join (enterprise, WEP/TKIP, …), nekodrop runs **Take the card when sharing** instead, and Windows' Wi-Fi keeps working.

Not sure which mode you want? See [Modes](Modes-Concurrent-vs-On-Demand-en).

## Why some features aren't there

Since v2.7.4, **a new install turns on only AirDrop and the radar view**. Everything else is an optional module: Android sharing, LocalSend, Quick Share, relay, themes, the floating drop window, the list and grid views, and more. Open **Settings → Plugins**, click **Add**, then **Apply changes**; there's nothing extra to download. Upgrading from an older version keeps whatever you had on. See [Plugins, store and themes](Plugins-Store-and-Themes-en).

## Language

The app comes in 简体中文, English, 繁體中文, 日本語, 한국어, Français, Español, Русский and Українська. Change it in **Settings → General → Language**. You can help improve translations on [Crowdin](https://crowdin.com/project/nekodrop).

## Next

- Sending and receiving: [Sending and receiving](Sending-and-Receiving-en).
- iPhone can't see the PC: set AirDrop on the iPhone to **Everyone for 10 Minutes**, then see the [FAQ](FAQ-and-Troubleshooting-en).
- Want to back out: Start menu → **nekodrop - restore Windows Wi-Fi**; see [Uninstall and restore](Uninstall-and-Restore-Wi-Fi-en).

## Upgrading

nekodrop checks for updates itself and tells you; click **Update**. You don't need to uninstall the old version first. See [Updates and release channels](Release-Channels-en).
