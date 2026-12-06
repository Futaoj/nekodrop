# nekodrop Wiki

[简体中文](Home) · English

nekodrop is an open-source Windows app that lets **the Wi-Fi card already built into your laptop (or desktop) send and receive AirDrop with iPhones, iPads and Macs**. The Apple device needs no app, and the PC needs no USB dongle, no Secure Boot changes and no virtual machine.

It can also share with Android phones (Android Share / Mutual Transmission Alliance, Xiaomi Share, Google Quick Share and Huawei Share, all experimental) and with devices running LocalSend.

This wiki explains, in plain language, what nekodrop does, how to install it, why things like "my Windows Wi-Fi icon disappeared" happen, and what to do when something goes wrong.

![The nekodrop panel, with nearby devices on the radar (Chinese interface shown)](https://raw.githubusercontent.com/zheznanohana/nekodrop/main/docs/screenshots/main-radar.png)

## Start here

| I want to… | Read |
|---|---|
| Check whether my Wi-Fi card works | [Supported cards](Supported-Cards-en) |
| Install nekodrop | [Installation](Installation-en) |
| Send and receive my first file | [Sending and receiving](Sending-and-Receiving-en) |
| Understand "Wi-Fi and AirDrop together" vs "Take the card when sharing" | [Modes: Concurrent vs On demand](Modes-Concurrent-vs-On-Demand-en) |
| Learn how it actually works | [How it works](How-It-Works-en) |
| Be visible to iPhones set to Contacts Only | [Apple ID and Contacts Only](Apple-ID-Contacts-Only-en) |
| Share with Android phones or LocalSend | [Android and LocalSend](Android-and-LocalSend-en) |
| Add Android sharing, the floating drop window, themes and other extras | [Plugins, store and themes](Plugins-Store-and-Themes-en) |
| Fix a problem | [FAQ and troubleshooting](FAQ-and-Troubleshooting-en) |
| Report a bug to the developers | [Diagnostics and feedback](Diagnostics-and-Feedback-en) |
| Give the card back to Windows / uninstall | [Uninstall and restore Windows Wi-Fi](Uninstall-and-Restore-Wi-Fi-en) |
| Choose stable or preview builds | [Updates and release channels](Release-Channels-en) |

## nekodrop in thirty seconds

- **AirDrop needs the card to speak Apple's dialect.** Apple devices transfer files over a direct wireless link called AWDL. The Wi-Fi driver Windows ships doesn't speak it.
- **So nekodrop temporarily takes over your Wi-Fi card.** It swaps the vendor's driver for a tiny proxy driver, then drives the card from its own programs, so the card can speak AWDL and (on supported cards) stay connected to your router at the same time.
- **While nekodrop holds the card, Windows can't see a Wi-Fi card any more.** That's why the taskbar Wi-Fi icon disappears and the mobile hotspot won't start. This is expected; see [Modes](Modes-Concurrent-vs-On-Demand-en).
- **Bluetooth has to work.** iPhones use Bluetooth to notice that a device nearby wants to AirDrop, and the PC uses Bluetooth to wake the iPhone.
- **A new install starts with the essentials:** AirDrop and the radar view. Add Android sharing, the floating drop window, themes and more in **Settings → Plugins**; see [Plugins, store and themes](Plugins-Store-and-Themes-en).
- **You can always undo it in one click:** Start menu → **nekodrop - restore Windows Wi-Fi** hands the card straight back to the vendor's Windows driver.

## Requirements

- Windows 10 version 2004 (build 19041) or later, or Windows 11, 64-bit.
- A [supported Wi-Fi card](Supported-Cards-en) (Intel, some MediaTek / AMD, some Realtek).
- Bluetooth turned on and working.

## Links

- Source code and downloads: <https://github.com/zheznanohana/nekodrop>
- Latest release: <https://github.com/zheznanohana/nekodrop/releases/latest>
- Changelog: <https://github.com/zheznanohana/nekodrop/blob/main/CHANGELOG.md>
- Help translate the app: <https://crowdin.com/project/nekodrop>
- User QQ group: **1137780084**

> nekodrop is an independent open-source project (GPL-2.0), not affiliated with Apple, Google, Huawei, Xiaomi, Intel, MediaTek or Realtek. It temporarily takes over your Wi-Fi card, is experimental, and comes with no warranty.
