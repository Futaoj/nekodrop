# FAQ and troubleshooting

[简体中文](FAQ-and-Troubleshooting) · English

The two most important things first:

- **Something's badly wrong, or you've lost internet**: Start menu → **nekodrop - restore Windows Wi-Fi** gives the card straight back to Windows (see [Uninstall and restore](Uninstall-and-Restore-Wi-Fi-en)).
- **You want the developers to look**: make a diagnostic report and open an issue (see [Diagnostics and feedback](Diagnostics-and-Feedback-en)).

---

## 1. Finding devices

### The iPhone can't see the PC

Try in order:

1. Set AirDrop on the iPhone to **Everyone for 10 Minutes** (Contacts Only also works if the PC has an Apple ID identity).
2. Turn AirDrop off and on again on the iPhone (clears stale cached entries).
3. Unlock the iPhone, keep the screen on and the share sheet open, near the PC; turn off Focus.
4. **Make sure the PC's Bluetooth is on and working.** AirDrop says hello over Bluetooth first; without it iPhones rarely see the PC. If the radar says "Windows did not start Bluetooth advertising…", Bluetooth is the problem.
5. Check nekodrop says "Ready to share" and the AirDrop logo at the top left is coloured.
6. In **On-demand mode**, the iPhone sees the PC only after the PC has taken the card, a few seconds later. You can also click **Start looking** on the radar.

### The PC sees the iPhone, but the iPhone doesn't list the PC (iPhone → PC still works)

This is usually the iPhone's AirDrop state getting stuck: it spins forever and never lists the PC. On one iPhone 14 Pro (iOS 18.7.8), the only fix was **restarting the iPhone**. Try in this order:

1. Restart the Apple device;
2. Toggle Bluetooth off and on, and Wi-Fi off and on;
3. Set AirDrop to Everyone for 10 Minutes and stay on the share sheet;
4. Unlock the screen and turn off Focus.

### The PC only sees the iPhone while it is sending, never otherwise

Two common causes:

1. **The iPhone's AirDrop is "Contacts Only" and the PC has no Apple ID signed in.** The iPhone tells its name only to devices it knows, so it is never listed; the moment you open the share sheet it broadcasts fully, which is why it shows up "only while sending". Set the iPhone's AirDrop to **Everyone for 10 Minutes**, or sign the PC in with the same Apple ID (see [Apple ID and Contacts Only](Apple-ID-Contacts-Only-en)). Since v2.5.3 the radar says so directly.
2. **The phone and the PC are on two different access points whose 5 GHz channels differ.** AWDL is only visible on one channel: with the phone roamed to the second AP and the PC still on channel 149 of the first, the two cannot hear each other at all. A mesh with a wired backhaul does not need different channels to avoid interference: set both APs' 5 GHz to the same channel (149/80, for example), or "forget" the second AP on the phone so it stays on the main one.

### The PC is slow to find the iPhone

The PC wakes iPhones with a Bluetooth beacon. Make sure Bluetooth is on; if the beacon can't be sent, the diagnostic report says why.

### The PC appears twice on the iPhone

A stale cached entry from an earlier run. Turn AirDrop off and on again on the iPhone.

### AirDrop stops working once nekodrop joins Wi-Fi

Most likely the router's 5 GHz channel differs from AirDrop's (44 or 149) and the card can't keep up hopping between them. You can:

- turn on **Settings → Card & advanced → Experimental → "Apple-style time sharing when Wi-Fi and AirDrop use different channels"** ([#35](https://github.com/zheznanohana/nekodrop/issues/35));
- if the PC is on Ethernet, disconnect nekodrop's Wi-Fi in the **Wi-Fi…** window;
- or move the router's 5 GHz channel to 44 or 149.

### In some countries/regions the iPhone never sees the PC

Where the card refuses the country code, the 5 GHz AirDrop channel starts "passive": the PC sends nothing until it hears an iPhone or a nearby router. Try **Experimental → "Faster unlock of a passive 5 GHz channel"**.

### Both sides see each other, but every transfer times out

v2.4.6 fixed a cause of this: when the iPhone's real AWDL address didn't match the one worked out from its IPv6 address, everything the PC sent back was dropped ([#30](https://github.com/zheznanohana/nekodrop/issues/30)). Update to the latest version first.

---

## 2. Speed

### Sending to the iPhone is slow

- It's slower when nekodrop's 5 GHz Wi-Fi is on a different channel than AirDrop. Disconnecting nekodrop's Wi-Fi (for example while on Ethernet), or moving the router to AirDrop's channel, helps a lot.
- Intel AX210 / AX211 / AX411: v2.4.1 fixed aggregated sending; PC → iPhone went from a few MB/s to about 20–58 MB/s ([#133](https://github.com/zheznanohana/nekodrop/pull/133)). Update.
- Try **Experimental → "High-throughput mode (Wi-Fi 6 HE80 + MTU 1500)"** (for AX200 and newer, MT7922, MT7925; turn it off if transfers stall).

### Internet is slower in Concurrent mode

Expected: the card time-shares between your router and AirDrop. For full-speed internet, switch to **Take the card when sharing**. Intel cards also have two experimental switches, off by default: "Experimental Wi-Fi 6 internet" and "Experimental data-plane acceleration". Turn them off if anything misbehaves.

---

## 3. Internet and Windows Wi-Fi

### The Windows Wi-Fi icon is gone / WLAN is missing from Settings

**Expected in Concurrent mode**: nekodrop holds the card, Windows doesn't see a Wi-Fi card, and internet goes through the "wired" adapter named nekodrop. Change networks with tray → **Wi-Fi…**. For Windows' own Wi-Fi, switch to **Take the card when sharing** or **Pause AirDrop**. See [Modes](Modes-Concurrent-vs-On-Demand-en).

### After boot I'm offline until nekodrop starts

In Concurrent mode the card belongs to nekodrop from boot on, so Windows can't connect first. To be online right at boot, use On demand ([#159](https://github.com/zheznanohana/nekodrop/issues/159)).

### Mobile hotspot won't start

You can't run a hotspot while nekodrop holds the card, and hotspot mode isn't planned for now. Switch to On demand or Pause AirDrop when you need one ([#156](https://github.com/zheznanohana/nekodrop/issues/156)).

### Some apps or games can't sign in or don't show a QR code

Some apps need a Windows wireless adapter, and Concurrent mode has none. Switch to On demand for them ([#33](https://github.com/zheznanohana/nekodrop/issues/33)).

### No internet in Concurrent mode

Open tray → **Wi-Fi…** and check you're connected, then:

| Situation | Fix |
|---|---|
| Campus, hotel or airport network with a web sign-in | Click **Open sign-in page** under the current network in **Wi-Fi…** |
| Enterprise / 802.1X (eduroam, PEAP) | Not supported in Concurrent yet; nekodrop falls back to On demand ([#158](https://github.com/zheznanohana/nekodrop/issues/158)) |
| "Running on demand: This Wi-Fi is WPA/WPA2 mixed (TKIP for broadcasts)…", or WEP / TKIP | Set the router to "WPA2-PSK (AES)", then choose Concurrent again in the tray menu |
| MediaTek card and your Wi-Fi is 2.4 GHz only | These cards join only 5 GHz in Concurrent; turn on the router's 5 GHz or use On demand ([#162](https://github.com/zheznanohana/nekodrop/issues/162)) |
| WPA3-only network | Experimental, not well tested; use On demand if it won't connect |

### Web pages stop loading after the PC sits idle for a long time

v2.4.1 and v2.4.2 fixed several causes: restarting the radio after sleep, rejoining when the router changes channel, and Intel cards missing the router's multicast so IPv6 / DNS expired. Update to the latest version.

### Web pages fail with FlClash or mihomo TUN on

In Concurrent mode, a proxy tool picking its interface automatically may skip nekodrop's virtual adapter. Turn TUN off and run in PowerShell:

```powershell
Get-NetRoute -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' | Format-Table InterfaceAlias, NextHop
```

Find nekodrop's adapter name in the `InterfaceAlias` column (usually `nekodrop`), then:

- **FlClash (Windows)**: Network → Options → Outbound interface → Custom, and enter that name.
- **mihomo**: add `interface-name: "nekodrop"` at the top level of your YAML config and reload it.

Change it back when you go online through another adapter. Details in the repository's [Support page](https://github.com/zheznanohana/nekodrop/blob/main/docs/SUPPORT.md).

### After the card went back to Windows, the Wi-Fi password was gone

Windows sometimes rejected the encrypted password nekodrop put back. Since v2.4.6 the service decrypts it and hands it to Windows to store again ([#157](https://github.com/zheznanohana/nekodrop/issues/157)). Update.

### In On-demand mode the card isn't given back after a transfer

With AirDrop open, an iPhone keeps sending multicast packets, which used to count as an ongoing transfer and kept resetting the idle timer. Fixed in v2.4.6 ([#153](https://github.com/zheznanohana/nekodrop/issues/153), [#157](https://github.com/zheznanohana/nekodrop/issues/157)). You can also shorten **On-demand idle timeout** or turn on **Release Wi-Fi card right after transfer (On demand)** in Settings → Network.

---

## 4. Installing and starting

### The installer fails at the card step

This PC has no Wi-Fi card nekodrop supports. The installer lists the cards it found and why. See [Supported cards](Supported-Cards-en). Wired and USB adapters don't work ([#144](https://github.com/zheznanohana/nekodrop/issues/144)).

### The installer says Windows is too old

You need Windows 10 2004 (build 19041) or later ([#154](https://github.com/zheznanohana/nekodrop/issues/154)).

### "No card detected"

If your card is in the supported list, choose its model by hand in **Settings → Card & advanced → Wi-Fi card**.

### "AirDrop error", or the radio won't start

1. Make a [diagnostic report](Diagnostics-and-Feedback-en) first. It includes a step-by-step check of the last radio start (driver binding → firmware → initialization → ready).
2. To get online first: Start menu → **nekodrop - restore Windows Wi-Fi**.
3. Open an issue with the report.

### Do I need to turn off Secure Boot or enable test mode?

No. nekodrop's driver is user-mode, and the certificate is created on your PC with its private key deleted straight away. See [How it works](How-It-Works-en).

### The cat disappeared from the tray

Start menu → **nekodrop** opens it again. Settings → General has "Start when I sign in to Windows".

---

## 5. Interface and drag-and-drop

### Dropping a file from Explorer on nekodrop does nothing (the cursor says no)

**nekodrop is running as administrator.** Windows UIPI silently refuses to hand a drag from Explorer to an elevated window, so the drop never reaches the program and the window says nothing.

Start it normally instead: the Start menu or a desktop shortcut, not "Run as administrator". If an installer script started it, it may have inherited elevation; quit it and open it again. Settings → General now shows a note about this.

### Finder's AirDrop shows the same device twice

One of them is the "receiving" entry: when a device sends to you, macOS lists that device for the duration of the transfer. It disappears afterwards; it is not a duplicate registration, and it is not something nekodrop does.

---

## 6. Privacy

### Does nekodrop upload my data?

No. nekodrop has no telemetry and no server of its own. It connects only when you use the matching feature: nearby devices (AirDrop / sharing), GitHub (update checks), Apple (only when you sign in with an Apple ID), and a link's website when you receive one (for the preview). Diagnostic reports are made on your PC and you decide whether to share them. Full list: [Privacy](https://github.com/zheznanohana/nekodrop/blob/main/docs/PRIVACY.md).

---

Didn't find your problem? Search the [Issues](https://github.com/zheznanohana/nekodrop/issues), or open a new one following [Diagnostics and feedback](Diagnostics-and-Feedback-en). There's also a QQ group: **1137780084**.
