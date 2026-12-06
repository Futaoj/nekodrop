# Architecture Overview

English · [简体中文](ARCHITECTURE.zh-CN.md) · [Back to README](readme/README.en.md) · [How it works](HOW-IT-WORKS.md)

The diagram below shows all four layers of nekodrop on Windows: nearby devices across six sharing protocols; the client with its module layer, protocol host, third-party modules and relay; the virtual interfaces and the system service (one radio backend per vendor); and five user-mode radio programs driving the built-in Wi-Fi card through a UMDF register proxy.

```mermaid
flowchart TB
    subgraph Peers["Nearby Devices · Six Sharing Protocols"]
        direction LR
        Apple["Apple Devices<br/>iPhone · iPad · Mac<br/>Native AirDrop (AWDL + BLE)"]
        Android["Android MTA Phones<br/>OPPO · OnePlus · realme and more<br/>MTA v2 (BLE + LAN)"]
        Xiaomi["Xiaomi / HyperOS (Experimental)<br/>Xiaomi Share (LAN)"]
        QsPeer["Quick Share Devices (Experimental)<br/>Pixel · Samsung · others"]
        HwPeer["Huawei / HarmonyOS (Experimental)<br/>Huawei Share (LAN)"]
        LocalSend["Cross-Platform Peers<br/>LocalSend v2 (mTLS LAN)"]
    end

    subgraph Store["Plugin Store (GitHub)"]
        direction LR
        Official["nekodrop-store (official)<br/>Listed after review · index.json signed (ECDSA P-256)"]
        Sources["Sources you add<br/>Any module or catalog repository (not reviewed)"]
    end

    subgraph Client["User Session · nekodrop.exe (C# WPF)"]
        direction TB
        UI["User Interface<br/>Radar / List / Grid · Tray · Explorer Menu · Finder Window · Toasts"]
        Modules["Module Layer (one plugin.json format)<br/>Settings → Plugins: nekodrop's own modules on/off (modules.json)<br/>Settings → Store: install · update · from file · submit"]
        Relay["Rule-Based Cross-Ecosystem Relay<br/>One-way / two-way per-device rules"]
        subgraph Engines["Protocol Engines"]
            direction LR
            AirDropEng["AirDrop Engine (Python)<br/>mDNS · HTTPS 8771 · BLE Wake<br/>appleid (Rust, Contacts Only)"]
            subgraph Host["ProtocolHost · Loaded when on, released when off, checked before start"]
                direction LR
                MtaEng["MTA (C#)<br/>BLE + LAN"]
                LsEng["LocalSend (C#)<br/>UDP / TCP 53317"]
                QsEng["Quick Share<br/>Python worker"]
                HwEng["Huawei Share<br/>Python worker (anDrop)"]
            end
            MiEng["Xiaomi Share (C#)<br/>Account Lyra Send · QR Receive"]
            Plugins["Third-Party Modules (PluginHost)<br/>Own process · JSON lines<br/>Enforced permissions · Own settings"]
        end
        UI --- Modules
        UI --- Relay
        Relay <--> AirDropEng
        Relay <--> Host
        Modules -. "on/off · install" .-> Host
        Modules -. "on/off · install" .-> Plugins
    end

    subgraph NetSvc["Virtual Interfaces & System Service"]
        direction LR
        Awdl["awdl0 Virtual Interface<br/>Wintun IPv6 · awdld (OWL AWDL Stack)"]
        Lan["LAN Data Path (IPv4)<br/>nekodrop TAP Adapter<br/>or Native Windows Wi-Fi / Ethernet"]
        Svc["NekoDropService (SYSTEM)<br/>Card Catalog · Concurrent / On-Demand · Wi-Fi Manager · Watchdogs<br/>One backend per vendor: Intel / MediaTek / Realtek<br/>One chip module per chip family (launch and behaviour)"]
    end

    subgraph Driver["Pure User-Mode Radio & Hardware (No Kernel Driver by Default)"]
        direction TB
        Radio["5 User-Mode Radio Programs (SHM / Pipe)<br/>Intel: iwxradio (AX200~AX211 / AX203 / 9560 / BE200)<br/>MediaTek: mtradio (MT7902 / MT7925) · mtkradio (MT7921 / MT7922)<br/>Realtek: devourer (RTL8852BE / CE) · rtw89radio (RTL8922AE), AirDrop only"]
        Proxy["UMDF Register-Proxy Driver (winawdl_regproxy)<br/>User-Mode DMA · No Secure Boot Off / No Test Signing"]
        Nic["Built-In PCIe / CNVi Wi-Fi Card<br/>MAC 0: AWDL (ch 6 / 44 / 149) · MAC 1: Router Wi-Fi Station"]
        Radio --> Proxy --> Nic
    end

    Official -->|"signature checked"| Modules
    Sources -->|"marked not reviewed"| Modules

    Apple <-->|"AWDL + BLE"| AirDropEng
    Android <-->|"BLE + LAN"| MtaEng
    LocalSend <-->|"LAN 53317"| LsEng
    Xiaomi <-->|"LAN"| MiEng
    QsPeer <-->|"LAN"| QsEng
    HwPeer <-->|"LAN"| HwEng

    AirDropEng <--> Awdl
    Host <--> Lan
    MiEng <--> Lan
    Plugins <--> Lan
    UI -.->|"JSON Named Pipe"| Svc

    Awdl <-->|"Lock-Free SHM"| Radio
    Lan <-->|"Ethernet Bridge (Concurrent)"| Radio
    Svc -->|"Card Ownership & Supervision"| Radio

    style Peers fill:transparent,stroke:#8b5cf6,stroke-width:1.5px
    style Store fill:transparent,stroke:#ec4899,stroke-width:1.5px
    style Client fill:transparent,stroke:#3b82f6,stroke-width:1.5px
    style Engines fill:transparent,stroke:#60a5fa,stroke-dasharray: 4 3
    style Host fill:transparent,stroke:#94a3b8,stroke-dasharray: 2 2
    style NetSvc fill:transparent,stroke:#10b981,stroke-width:1.5px
    style Driver fill:transparent,stroke:#f59e0b,stroke-width:1.5px
```

## Layer Summary

1. **Nearby Devices:** native Apple AirDrop, Android MTA v2, cross-platform LocalSend v2, and experimental Xiaomi Share, Google Quick Share and Huawei Share, all in one radar and send window.
2. **User Session (`nekodrop.exe`):** the UI, Explorer menu, notifications and the **rule-based relay**. **Module layer:** AirDrop is the core and everything else is a module; nekodrop's own modules and third-party ones share one `plugin.json` format ([module guide](MODULE-GUIDE.md)). A new install turns on only AirDrop, other modules are switched on in Settings → Plugins, and updates keep what you had. **ProtocolHost** runs MTA, LocalSend, Quick Share and Huawei Share: created when turned on, released when turned off, and checked before start (Bluetooth LE, the bundled Python). Quick Share and Huawei Share each run a Python worker over JSON lines; Huawei Share reuses [anDrop](https://github.com/TakeruF/androp)'s runtime (GPL-3.0). **Third-party modules** are started by `PluginHost` as their own processes on the same JSON lines; what they may do is set by the permissions in their manifest and enforced by nekodrop, and the settings they declare appear in Settings.
3. **Plugin Store:** modules in the official [`nekodrop-store`](https://github.com/zheznanohana/nekodrop-store) are listed after the maintainer reviews them; CI signs `index.json` and nekodrop checks it with a built-in public key. You can also add someone's module repository (marked not reviewed) or install from a file.
4. **Virtual Interfaces & System Service:** `awdld` exposes `awdl0` (Wintun IPv6) for AirDrop; the other protocols' LAN traffic bridges through the `"nekodrop"` TAP adapter in Concurrent mode or uses native Windows Wi-Fi/Ethernet in On-Demand/wired setups. `NekoDropService` handles card matching, mode switching, Wi-Fi management and watchdogs; the radio backends are one per vendor (Intel / MediaTek / Realtek), each chip's launch options and behaviour live in its chip module, and only the vendor of this PC's card is loaded.
5. **User-Mode Radio & Hardware:** `winawdl_regproxy` (UMDF) maps the card's registers and interrupts into the user-mode radio process, with no custom kernel driver on the default path. Both Realtek backends do AirDrop only (monitor and inject) and offer no MAC 1 station. The repo also holds a shelved WiFiCx kernel driver (`kdriver/`) that is not on the default path.

For deeper internals, see [How it works](HOW-IT-WORKS.md), [Design notes](DESIGN.md), [Client & service](CLIENT.md) and the [module reference](PLUGINS.md).
