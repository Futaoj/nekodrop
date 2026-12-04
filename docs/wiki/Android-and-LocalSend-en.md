# Android and LocalSend (experimental)

[简体中文](Android-and-LocalSend) · English

Besides AirDrop, nekodrop can share with Android phones and with devices running LocalSend. These features are **all experimental and off by default**; turn them on in **Settings → Sharing & relay**.

## The big difference from AirDrop: same local network

AirDrop is a direct wireless link between the PC and the iPhone, with no router involved. The Android / LocalSend options below **go over your local network**: the PC and the phone must be on **the same Wi-Fi (or the same LAN)**. They don't need to take the Wi-Fi card, but the PC does need to be on that network.

## At a glance

| Feature | Switch in Settings | Peers | App on the peer? | Status |
|---|---|---|---|---|
| Android Share (Mutual Transmission Alliance, MTA) | Enable Android Share (same-LAN bidirectional) | Tested: OPPO / OnePlus / realme; vivo / Honor untested | No | Experimental |
| Xiaomi Share | Native PC → phone + QR receive | Xiaomi, Redmi, HyperOS / MIUI | Phone: no; PC: one Xiaomi account sign-in | Experimental; verified with 12S Ultra and 17 Pro Max, still working with MiPcContinuity stopped |
| Google Quick Share | Enable Quick Share (same network) | Pixel, Samsung and other Android phones with Quick Share built in | No | Experimental |
| Huawei Share | Enable Huawei Share (same network) | Huawei and HarmonyOS phones and tablets | No | Experimental, **not yet tested with a Huawei device on Windows** |
| LocalSend | Enable LocalSend (same network) | Android, iPhone, Mac, Windows, Linux | Yes, [LocalSend](https://localsend.org/) | Experimental |

## Android Share (MTA)

- **Receiving**: turn the switch on and keep the PC's Bluetooth on. OPPO / OnePlus / realme phones see this PC directly in the system share sheet (under your Windows computer name).
- **Sending**: turn on Share / O+ Connect on the phone, then click it on nekodrop's radar or list.
- Discovery uses **Bluetooth**; files go over the LAN.
- **Speed note**: in Concurrent mode Android → PC is fast; PC → Android can be only about 2 MB/s on some routers. For big files, switch to On demand, or get online through Ethernet or a second network card.
- **A brand isn't found?** Settings → Sharing & relay has **Scan & export BLE diagnostics…**: turn on Share on the phone, scan for about 8 seconds, and the exported report has device names and Bluetooth MAC addresses removed. Attach it to an issue to help add that brand (related: [#161](https://github.com/zheznanohana/nekodrop/issues/161), [#146](https://github.com/zheznanohana/nekodrop/issues/146)).

## Google Quick Share

- Set Quick Share on the phone to receive from **Everyone**.
- When receiving, **compare the code** on both devices, then accept by hand. There's no "Always accept" here.
- Contacts, text and Wi-Fi Direct aren't supported, and Quick Share devices can't be used in relay rules.
- IPv4 LAN only; uses TCP 53318 and mDNS (UDP 5353).
- Please report your phone model, Android version and direction in [#128](https://github.com/zheznanohana/nekodrop/issues/128).

## Xiaomi Share (HyperOS / MIUI)

- In **Settings → Sharing & relay**, turn on **Enable Xiaomi Share** and click **Xiaomi account…** to sign in once by QR. This is account sign-in, not a per-transfer device pairing QR.
- Keep the phone and PC on the same Wi-Fi / LAN and leave the built-in Xiaomi Share enabled. NekoDrop then discovers the phone over mDNS; send from the radar or **Send to Xiaomi phone…**.
- PC → phone uses native Lyra: same-account device certificate authentication, KCP, AES-GCM and MiShare `FileSendProtocol`. It uses neither ADB nor Xiaomi PC Manager and never calls `MiPcContinuity`.
- Verified with Xiaomi 12S Ultra and 17 Pro Max: after one successful transfer, the official `MiPcContinuity` process was stopped and a second transfer still completed; the phone file's SHA-256 matched the PC source.
- **Phone → PC** still uses the original QR receiver. Incoming files are staged as `.part` files and published only after size and MD5 verification. Dependency-free native receive is currently blocked by HyperOS's Wi-Fi Direct requirement for the PC identity, so it is not claimed as supported.
- Native send uses mDNS, UDP KCP and dynamic ports; legacy QR receive uses TCP 38181–38200. The installer maintains local-subnet-only firewall rules.

## Huawei Share

- For the first transfer, set Huawei Share on the phone to **Everyone**; afterwards "devices you've shared with" works too.
- The protocol code is [anDrop](https://github.com/TakeruF/androp)'s Huawei Share implementation (GPL-3.0), run in a separate process. anDrop's author tested it on a Huawei Pura 70 / HarmonyOS 7, but it **has not been tested with a Huawei device on Windows**. Feedback is welcome.
- No "Always accept", and Huawei Share devices can't be used in relay rules.
- IPv4 LAN only; uses UDP 5684 (discovery) and TCP 38790–38819 (receiving).

## LocalSend

- Share with any device running LocalSend: Android, iPhone, Mac, Windows, Linux. Devices appear on the radar and in "Send with nekodrop".
- Uses TCP / UDP port 53317, so **the official LocalSend can't run on the same PC at the same time**.
- Receivers that ask for a PIN aren't supported yet.
- Keep LocalSend in the foreground on the other device (it may stop receiving when locked or in the background).

## Relay: pass files on automatically

In **Settings → Sharing & relay → Relay: pass files on by rule**, add rules that say "whose files go on to which device". For example: photos a OnePlus phone sends to the PC go straight on to your iPhone.

- Any mix of iPhone, Android (Android Share) and LocalSend devices; **Add both ways** adds a rule in each direction.
- One destination per source. Only the sources in rules are accepted and passed on automatically; anyone else's files are received as usual.
- If the destination isn't around, the files stay on the PC.
- AirDrop and Android Share devices are matched by device name (re-add a phone after renaming it); LocalSend devices by certificate fingerprint.
- Quick Share and Huawei Share devices can't be used in rules yet.

## Firewall and ports

The installer adds the firewall rules these need (local subnet only). If you use a third-party firewall and transfers keep timing out, check that the ports above aren't blocked.
