# How it works

[简体中文](How-It-Works) · English

This page starts with an analogy, then goes into the technical details. If you just want to use nekodrop, the first section is enough.

## The one-paragraph version

> Apple devices AirDrop over a "wireless dialect" called **AWDL**, after saying hello over **Bluetooth**. Windows' Wi-Fi drivers don't speak that dialect. nekodrop **temporarily replaces the card's "driver" (in both senses) with itself**, drives the card so it can speak AWDL, and hands the card back to Windows' original driver when it's done.

That directly explains the things users run into most:

| What you see | Why |
|---|---|
| In Concurrent mode Windows' Wi-Fi icon is gone and hotspot won't start | The card's driver is now nekodrop, so Windows no longer sees a Wi-Fi card. Internet goes through nekodrop's virtual adapter |
| In On-demand mode the internet drops while sharing | The card is borrowed for a while, and Windows has no card meanwhile |
| With Bluetooth off, iPhones can't see the PC | AirDrop says hello over Bluetooth before switching to Wi-Fi for the transfer |
| Only certain cards work | nekodrop needs its own driver for each chip family |
| Some cards join only 5 GHz in Concurrent mode | Under nekodrop's driver these chips can't send acknowledged frames on 2.4 GHz |
| Slower when the router and AirDrop are on different channels | A card can only be on one channel at a time, so it has to hop |

## Overall layout

```
 nekodrop.exe (tray app, runs in your user session)
   │  · UI, notifications, "Send with nekodrop" in Explorer
   │  · AirDrop engine (Python), Bluetooth beacon
   │  · optional modules: Android Share / Xiaomi Share / LocalSend / Quick Share / Huawei Share (experimental)
   │  · third-party modules: each in its own Windows sandbox (AppContainer)
   │
   │  JSON pipe
   ▼
 NekoDropService (background service, SYSTEM)
   · takes / returns the card, manages Wi-Fi, watchdog (restarts whatever stops)
   │
   ├── user-mode radio driver (one per chip family)
   │     ├ interface 0: AWDL (for AirDrop)
   │     └ interface 1: ordinary Wi-Fi client to your router (Concurrent mode, on cards that support it)
   │           │
   │           └──► bridged to the "nekodrop" virtual adapter (TAP) ── Windows' internet
   │
   ├── awdld (AWDL protocol) ──► awdl0 virtual adapter (IPv6) ── the AirDrop engine sends/receives on it
   │
   └── register proxy driver (UMDF, tiny) ── hands the card's registers and interrupts to the radio
```

## Layer by layer

### 1. The register proxy: swapping the driver

At install time nekodrop signs, locally on your PC, a very small **UMDF user-mode driver** (the register proxy). When the card is taken, the service binds the card to this proxy instead of the Intel / MediaTek / Realtek driver.

The proxy does almost nothing itself: it hands the card's registers and interrupts to an ordinary user-mode program. **None of nekodrop's own code runs in the Windows kernel**, which is why you don't need to turn off Secure Boot or enable test mode. If something goes wrong, the worst case is that the card stops working for a while, and [one-click restore](Uninstall-and-Restore-Wi-Fi-en) puts the vendor driver back.

> It also means **a card has exactly one driver at a time**. While the proxy holds it, Windows' vendor Wi-Fi driver isn't running, so Windows' Wi-Fi list naturally disappears.

### 2. The user-mode radio: nekodrop's own card driver

The card is really driven by an ordinary program (a radio), one per chip family:

| Radio | Program | Cards | Origin |
|---|---|---|---|
| `iwxradio` | `nekodrop-radio.exe` | Intel AX200 / AX201 / AX210 / AX211 / AX411 / AX203 / 9560, BE200 / BE201 (experimental) | Port of the OpenBSD / itlwm `iwx` driver (ForbiddenItlwm) |
| `mtradio` | `nekodrop-radio-mt.exe` | MediaTek MT7902, MT7925 / AMD RZ717, MT7927 / AMD RZ738 | Linux `mt76` ported to user mode |
| `mtkradio` | `nekodrop-radio-mtk.exe` | MediaTek MT7922 / AMD RZ616, MT7921 / AMD RZ608 | Linux `mt76` ported to user mode |
| devourer | `nekodrop-radio-rtl.exe` | Realtek RTL8852CE, RTL8852BE | Based on winawdl / devourer |
| `rtw89radio` | `nekodrop-radio-rtw89.exe` | Realtek RTL8922AE | Linux `rtw89` ported to user mode |

The radio loads the card's firmware, exchanges data with the card through user-mode DMA, and runs two "interfaces" on one card:

- **Interface 0: AWDL.** Listens for and sends Apple's AWDL frames. AirDrop usually sits on channel 6, 44 or 149.
- **Interface 1: an ordinary Wi-Fi client.** Joins your router like any computer, with WPA2 (four-way handshake and so on). **Only some radios have this**: Intel (except BE200) and MT7902 / MT7925 / MT7922 do; Realtek, MT7921, MT7927 and BE200 currently don't, or have it switched off, so they run on demand only.

The service reads each card's capability list (`CardCatalog`): if a card can't keep Wi-Fi beside AirDrop, it runs on demand; if a card's Wi-Fi client can't do 2.4 GHz (these MediaTek cards), Concurrent mode joins only the router's 5 GHz band.

### 3. awdld: speaking AWDL

`awdld` (based on the open-source OWL, Open Wireless Link) implements Apple's AWDL protocol: it agrees with nearby Apple devices on "when we meet on which channel", and presents the direct link as an IPv6 virtual adapter, **awdl0**.

### 4. The AirDrop engine: moving files

A Python program (Python ships with the installer; you don't install it) implements AirDrop itself on awdl0: device discovery over mDNS, then HTTPS (port 8771 by default) for the `/Discover`, `/Ask` and `/Upload` steps, unpacking and writing files as they stream in.

### 5. Bluetooth: saying hello

Before any Wi-Fi transfer, AirDrop uses **Bluetooth Low Energy (BLE)**:

- An iPhone with the share sheet open advertises over Bluetooth that it wants to AirDrop. In On-demand mode, nekodrop's tray app passively listens for exactly this to know when to take the card.
- The PC also sends a Bluetooth beacon to wake nearby iPhones so they start listening for AirDrop and list the PC. It pulses again after a large transfer.

So **Bluetooth has to be on and working**. If Windows couldn't start Bluetooth advertising, the radar says "Windows did not start Bluetooth advertising. Check Bluetooth, or open AirDrop on the other device."

### 6. Internet: the nekodrop virtual adapter

In Concurrent mode, interface 1's traffic is bridged to a TAP virtual adapter named **nekodrop**. Windows treats it as a wired adapter and gets an address by DHCP itself. So:

- the network icon shows "wired";
- proxy tools (such as FlClash / mihomo in TUN mode) may need their outbound interface set to `nekodrop`, which the **Clash TUN switching** module can do for you; see the [FAQ](FAQ-and-Troubleshooting-en);
- by default it keeps the PC's original Wi-Fi MAC address, so the router still sees the same device.

## Why it can be slow, and why it time-shares

A card can be on only one channel at a time. If your router is on 5 GHz channel 36 and AirDrop is on 149, the card hops between them: some of the time with the router, some with the iPhone. That's why:

- AirDrop and internet are both slower in Concurrent mode than when one has the card alone;
- it's fastest when the router and AirDrop share a channel (the 53 MB/s figure was measured on an Intel AX201 with high-throughput mode on);
- **Settings → Card & advanced → Experimental** has "Apple-style time sharing when Wi-Fi and AirDrop use different channels", which tells the iPhone when the PC is away, as macOS does. On some machines it fixes "AirDrop stops working once nekodrop joins Wi-Fi" ([#35](https://github.com/zheznanohana/nekodrop/issues/35)).

## Optional modules and the sandbox

Android sharing, themes, the floating drop window and other extras are modules you can add or remove. nekodrop's own modules come with the installer; third-party ones run in a Windows sandbox and can use only the permissions listed when you install them. See [Plugins, store and themes](Plugins-Store-and-Themes-en).

## Giving the card back

When you pause AirDrop, on-demand goes idle, you quit, uninstall or run the one-click restore, the service stops the radio, binds the card to its original vendor driver again, and puts back the Wi-Fi networks Windows had saved. Windows then reconnects by itself.

## Further reading

- In the repository: [Architecture](https://github.com/zheznanohana/nekodrop/blob/main/docs/ARCHITECTURE.md), [How it works and building](https://github.com/zheznanohana/nekodrop/blob/main/docs/HOW-IT-WORKS.md)
- Drivers, DMA and risks: [DESIGN.md](https://github.com/zheznanohana/nekodrop/blob/main/docs/DESIGN.md)
- Multi-card architecture: [HARDWARE.md](https://github.com/zheznanohana/nekodrop/blob/main/docs/HARDWARE.md)
- Upstream code and licenses: [Credits](https://github.com/zheznanohana/nekodrop/blob/main/docs/CREDITS.md)
