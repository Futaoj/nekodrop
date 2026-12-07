# Credits, contributors and license

English · [简体中文](CREDITS.zh-CN.md) · [Back to README](readme/README.en.md)

## Contributors

Thanks to everyone who contributed code, documentation, and detailed hardware test reports:

- [@BaiBaiAi](https://github.com/BaiBaiAi): Windows → iPhone sending without a client certificate ([#13](../../../pull/13)), pipelined AWDL transmit so large uploads finish ([#15](../../../pull/15)), and the first AX210 test report ([#14](../../../issues/14)).
- [@XXD051030](https://github.com/XXD051030): the balanced Bluetooth coexistence mode for Intel cards, so the PC finds iPhones and Macs in seconds instead of minutes, with a careful before/after study on an AX200 ([#26](../../../pull/26)).
- [@GGBond-cer](https://github.com/GGBond-cer): detailed AX200 test reports that pinned down A-MPDU and speed issues ([#4](../../../issues/4)), uninstaller leftover root cause ([#22](../../../issues/22)), the throughput testing guide ([#28](../../../pull/28)), uninstaller cleanup fix ([#38](../../../pull/38)), deleting the downloaded installer after an update ([#44](../../../pull/44)), keeping the panel and file dialogs on the cursor's screen on mixed-DPI monitors ([#49](../../../pull/49)), live download speed in Settings updates ([#64](../../../pull/64)), choosing main panel or tray launch after an update ([#71](../../../pull/71)), and the manga ink & comic UI themes ([#249](../../../pull/249)).
- [@DaiJiequn](https://github.com/DaiJiequn): MediaTek MT7902 support, a user-mode port of Linux mt76 that runs AirDrop both ways on demand ([#34](../../../pull/34)), and its Concurrent mode (Wi-Fi beside AirDrop with the router's A-MPDUs), whose shared station code MT7921/MT7922 now use too ([#47](../../../pull/47)).
- [@sh17632](https://github.com/sh17632): the AirDrop-style radar and Share sheet design that became the 2.0 interface ([#36](../../../issues/36)), AX211 test reports ([#35](../../../issues/35)), IPv6-only mDNS answers for macOS ([#55](../../../pull/55)), experimental standby BLE beacon (`NEKODROP_BLE_STANDBY=1`, [#69](../../../pull/69)), deep macOS 15 / iOS 18 AWDL & BLE packet analysis ([#51](../../../issues/51), [#67](../../../issues/67)), stable AWDL address derivation ([#168](../../../pull/168)), installer trimming ([#214](../../../pull/214), [#222](../../../pull/222)), MTA v1 discovery ([#223](../../../pull/223)), pinned AirDrop channel ([#251](../../../pull/251)), and importing contacts after Apple ID sign-in ([#253](../../../pull/253)).
- [@YiHoooong](https://github.com/YiHoooong): MediaTek MT7922/MT7921 user-mode radio (`mtkradio`, [#40](../../../pull/40)), MT7922 channel-switch timeout / RX filter recovery and HE80 2SS LWTBL ([#65](../../../pull/65)), and sharing `owly` HE80 + MTU 1500 throughput findings.
- [@Yanlyn](https://github.com/Yanlyn): documented eduroam PEAP setup on Windows with AX201 ([#58](../../../pull/58)) and community MT7927 bring-up research ([#57](../../../issues/57)).
- [@lincoo2019](https://github.com/lincoo2019): Intel AX203 (Arrow Lake, `8086:7740`) hardware bring-up, two-way AirDrop, and concurrent transfer support ([#83](../../../pull/83), [#95](../../../pull/95)).
- [@Futaoj](https://github.com/Futaoj): a run of stability and speed fixes: Block Ack and QoS unicast splitting for concurrent sends on MediaTek Concurrent Wi-Fi ([#139](../../../pull/139)), below-4 GiB DMA page scanning on MT7902 ([#138](../../../pull/138)), service lifecycle races ([#114](../../../pull/114)), radio DMA shutdown order ([#113](../../../pull/113)), launch order after a silent install ([#112](../../../pull/112)), AWDL A-MSDU receive bounds ([#111](../../../pull/111)), mDNS QU unicast hop limit ([#110](../../../pull/110)), MediaTek ROM patch regions ([#106](../../../pull/106)), 40 ms upload completion ([#105](../../../pull/105)), slicing-by-8 CRC-32 ([#104](../../../pull/104)), keeping MT7925 Wi-Fi online across AirDrop toggles ([#163](../../../pull/163)), optional Clash TUN egress switching ([#196](../../../pull/196)), and Android Share / Huawei Share fixes ([#200](../../../pull/200), [#201](../../../pull/201), [#219](../../../pull/219), [#228](../../../pull/228)).
- [@Benson5650](https://github.com/Benson5650): MediaTek MT7925 support, pure user-mode 5 GHz AirDrop and Concurrent Wi-Fi ([#123](../../../pull/123), [#149](../../../pull/149), [#210](../../../pull/210)), idle CPU reduction ([#181](../../../pull/181)), multi-NIC LAN & BLE/RFCOMM Quick Share ([#226](../../../pull/226)), and native web URL sending over AirDrop / LocalSend / Quick Share ([#254](../../../pull/254)).
- [@FaithAluten](https://github.com/FaithAluten): fixed the tray overflow menu closing on hover ([#124](../../../pull/124)).
- [@CaoLiang114](https://github.com/CaoLiang114): BLE beacon under restricted `TEMP` ([#140](../../../pull/140)), AWDL IPv6 interface init error 1168 fix ([#164](../../../pull/164)), and MT7925 RX drop flags & descriptor return ([#211](../../../pull/211)).
- [@LiGonghao3](https://github.com/LiGonghao3): preventing service crash when saving Wi-Fi config fails ([#179](../../../pull/179)), upgrade recovery when the service was disabled after Wi-Fi restore ([#199](../../../pull/199)), fixing BLE bursts delaying on-demand Wi-Fi hand-back ([#212](../../../pull/212)), and waiting for existing TAP readiness on upgrade ([#213](../../../pull/213)).
- [@Zhanyuanium](https://github.com/Zhanyuanium): Intel Wi-Fi 7 BE201 (`8086:A840`) experimental on-demand and Concurrent Wi-Fi support ([#182](../../../pull/182), [#241](../../../pull/241)), creating the BE201 AWDL listener once per firmware boot to prevent rejoin crashes ([#243](../../../pull/243)), and matching transfer requests to peers by address ([#235](../../../pull/235)).
- [@fysdm](https://github.com/fysdm): installer size and runtime memory reductions — sharing the self-contained .NET 8 runtime between client and service, trimming embedded Python, sharing crypto wheels, and releasing hidden MainWindow when idle ([#187](../../../pull/187), [#188](../../../pull/188), [#189](../../../pull/189), [#190](../../../pull/190), [#191](../../../pull/191)).
- [@xiaohei2333](https://github.com/xiaohei2333): RTL8922AE (Wi-Fi 7) card-list support ([#204](../../../pull/204)); the same support later landed with [#233](../../../pull/233).
- [@ZyphrZero](https://github.com/ZyphrZero): scoped Intel AX201 SoF/HR2 (`8086:7AF0` + `SUBSYS_00748086`) support and thorough real-hardware test notes ([#230](../../../pull/230), [docs/AX201-SOF.md](AX201-SOF.md)); the drag-to-send floating window and default send devices ([#260](../../../pull/260)), unified Manga themes ([#261](../../../pull/261)), installer WOW64 fixes ([#262](../../../pull/262)) and the de-duplicated Explorer menu ([#264](../../../pull/264)).
- [@dddd-zdf](https://github.com/dddd-zdf): Realtek RTL8922AE (`10EC:8922`, Wi-Fi 7) user-mode radio (`rtw89radio`, [#233](../../../pull/233)), Block Ack throughput improvements reaching 22–33 MB/s ([#256](../../../pull/256)), and returning Wi-Fi to Windows when quitting from the tray ([#237](../../../pull/237)).
- [@xiaoyueRX](https://github.com/xiaoyueRX): Realtek RTL8852BE (`10EC:B852` / `B85B`) experimental on-demand support and hardware firmware/DMA verification ([#242](../../../pull/242)).
- [@GUOLTAI](https://github.com/GUOLTAI): a thorough investigation of Apple ID -22410 that found a stale ADI left by an old iTunes as the cause ([#244](../../../issues/244)), and a quick warning to everyone not to run the commands in a malicious comment.
- [@leod86](https://github.com/leod86): experimental Intel AX211 on Meteor Lake (`8086:7E40`, Ma + GF) support and real-hardware two-way verification ([#246](../../../pull/246)).
- [@jebhi](https://github.com/jebhi): automatically copying received AirDrop plain text and Apple Notes to the clipboard ([#248](../../../pull/248)).
- Plus everyone who shared full diagnostic logs to help track down real-world bugs across AX211, AX411/AX1690i, BE200, RTL8852CE, MT7922, and Apple ID sign-in ([#30](../../../issues/30), [#37](../../../issues/37), [#42](../../../issues/42), [#53](../../../issues/53), [#54](../../../issues/54), [#61](../../../issues/61), [#62](../../../issues/62), [#66](../../../issues/66)).

### Translations

- [@a3619453-cell](https://github.com/a3619453-cell): Traditional Chinese, 109 strings revised to follow Apple's official wording ([#259](../../../issues/259)).
- [@Benson5650](https://github.com/Benson5650): suggested Crowdin, and having AI fill in new strings for the community to review ([#259](../../../issues/259)).

Translators whose work on [Crowdin](https://crowdin.com/project/nekodrop) is adopted are listed here by language.

## Where the code comes from

nekodrop is built on other open-source projects. This section says exactly what was **used as source code** (copied, ported or bundled) and what was only **studied as a reference**.

### Source code used

| Project | License | What nekodrop takes from it | Where it ends up |
|---|---|---|---|
| [retropineaple/ForbiddenItlwm](https://github.com/retropineaple/ForbiddenItlwm) 0.6.0 (itlwm fork, macOS) | GPL-2.0 | The Intel 22000-series driver `hal_iwx`: firmware loading, TLV parsing, context info, TX/RX rings, firmware commands, the register header `if_iwxreg.h`. Its AWDL strategies too: channel following (the 44/149 min rule, country-code learning), receive Block Ack, promiscuous off during BA, rate stepping, host-side unicast resend, beacon hints | `iwxradio/`, ported from kernel C to a user-mode C++ driver |
| ForbiddenItlwm's firmware folder | Intel redistribution license | iwlwifi firmware `iwlwifi-Qu*-hr-b0-68.ucode` | shipped in `radio\firmware\` |
| [raph559/winawdl](https://github.com/raph559/winawdl) | MIT / GPL-2.0 (`radio/`) | The way to take over a PCIe Wi-Fi card from user mode on Windows: the UMDF register-proxy driver, user-mode DMA, the radio pipe protocol, and the RTL8852CE radio daemon (`radio/`) | `driver/regproxy/` (Intel + RTL8852CE PCI IDs), `iwxradio/` (pipe and DMA), `radio\nekodrop-radio-rtl.exe` |
| [raph559/devourer](https://github.com/raph559/devourer) (`winawdl/pcie-windows`) | GPL-2.0 | Realtek RTL8852CE user-mode PCIe driver (`KESTREL_8852C`, embedded firmware and A-MPDU stack) | built into `radio\nekodrop-radio-rtl.exe` (`licenses\devourer-GPL-2.0.txt`) |
| winawdl `awdl/` (`awdld`) | GPL-3.0-or-later (builds on OWL) | The AWDL daemon: OWL's protocol core with a Windows I/O layer and Wintun | built from source, shipped as `awdl\awdld.exe` |
| winawdl `airdrop/` | MIT | The AirDrop engine in Python: mDNS, the HTTPS receiver, the sender, the BLE beacon | shipped as `airdrop\` with two small patches (`scripts/patch-engine.py`: stable instance name, spare ports) |
| [JungyoKim/WirDrop](https://github.com/JungyoKim/WirDrop) | MIT | Its Apple ID sign-in, `appleid` and `appleid-anisette`: Apple's sign-in, the AirDrop certificate from aidc.apple.com, the iCloud contacts. Its identity layout and the record / hash handling of owly-airdrop (MIT) guided `installer/nekodrop_identity.py` | `appleid\appleid.exe`, `appleid\appleid-anisette.exe`, built from source with one patch (`scripts/patch-appleid.py`: phone numbers default to +86) |
| [seemoo-lab/owl](https://github.com/seemoo-lab/owl) | GPL-3.0 | The AWDL implementation inside `awdld` | through winawdl |
| [TakeruF/androp](https://github.com/TakeruF/androp) (`e16323d`) | GPL-3.0-only | Huawei Share on the LAN: CoAP discovery, RSA identity, AES-GCM, DFile transfers (`Sources/huawei_runtime.py`, `huawei_tcp.py`, `scripts/huawei-*.py`) | shipped unchanged in `huaweishare\androp\`, run in its own process by nekodrop's Windows adaptation (`installer/huaweishare/`, GPL-3.0); licence and notice in `huaweishare\LICENSE.androp.txt`, `NOTICE.androp.md` |
| [adityatelange/quickshare-cli-py](https://github.com/adityatelange/quickshare-cli-py) (`891c73b`) | MIT | Google Quick Share on the LAN: mDNS discovery, the encrypted handshake, sending and receiving (`src/quickshare/`) | shipped in `quickshare\quickshare\` with one small patch to the sender (`scripts/patch-quickshare.py`: socket lifecycle and local address), run in its own process by `quickshare-bridge.py`; licence in `quickshare\LICENSE.quickshare-cli.txt` |
| [HyperClix](https://github.com/ZeroFormStudio/HyperClix) | MIT | Xiaomi Lyra / MiShare protocol definitions and wire behaviour, including mDNS AppData, KCP, same-account authentication, Networking services, bidirectional `FileSendProtocol`, SDK `server_info`, and receive-side readiness | independently reimplemented in C#; adapted protocol schemas are in `app\client\Protocols\xiaomi\` with the upstream licence in `LICENSE.hyperclix.txt` |
| [QRCoder](https://github.com/codebude/QRCoder) 1.9.0 | MIT | Xiaomi Share pairing QR raster generation | NuGet dependency `QRCoder.dll` |
| [Wintun](https://www.wintun.net/) | Wintun license | The `awdl0` virtual interface | `awdl\wintun.dll` (prebuilt) |
| [TAP-Windows6](https://github.com/OpenVPN/tap-windows6) | GPL-2.0 / OpenVPN | The "nekodrop" virtual Ethernet adapter for Windows' internet | installed by the setup (signed OpenVPN installer) |

### Studied as references (no code copied)

| Project | What it was used for |
|---|---|
| OpenBSD `iwx(4)`, Linux `iwlwifi` | How the firmware, UMAC scan, station mode and keys work |
| [seemoo-lab/opendrop](https://github.com/seemoo-lab/opendrop) | The AirDrop protocol (`/Discover`, `/Ask`, `/Upload`, mDNS records) |
| [microsoft/Windows-driver-samples](https://github.com/microsoft/Windows-driver-samples) | WiFiCx structure for the shelved kernel driver (`kdriver/`) |
| [t4t5/owly](https://github.com/t4t5/owly), [`YiHoooong/owly`](https://github.com/YiHoooong/owly/tree/feat/windows-mtkradio), [JungyoKim/WirDrop](https://github.com/JungyoKim/WirDrop) | Other AirDrop-on-other-platforms implementations, compared during design (including HE80 + MTU 1500 high-throughput reference) |
| [victorlpgazolli/open_share_me](https://github.com/victorlpgazolli/open_share_me) | Xiaomi MiDrop / ShareMe QR pairing, legacy DH/DES control messages, and HTTP/1.0 file-list format; reimplemented in C# rather than copied |
| [est/mtapy](https://github.com/est/mtapy) | MTA v1 BLE service/characteristic identities and the remaining two-way discovery requirements |
| [ndpyzwy-0w0/DropBridge](https://github.com/ndpyzwy-0w0/DropBridge) | UX design references: system toast hero preview + "Copy to clipboard" button (with Bitmap + FileDrop dual-format copy and received-folder boundary check) and automatic sibling JPG copy for HEIC / Live Photos |

### Written for nekodrop

- `iwxradio/`: the user-mode port itself, plus everything Windows-specific: running two MACs at once (AWDL listener plus Wi-Fi station on its own PHY), lock-free 4+4 MiB SHM data plane, 8 KiB RX DMA, station mode with WPA2 (4-way handshake, keys in firmware, TLC rate control), bridging to TAP, firmware UMAC scan, beacon parsing and security detection.
- `app/service/`: the Windows service: card ownership, radio and awdld supervision, the Wi-Fi manager (DPAPI-encrypted saved networks, auto-connect, hidden networks, captive-portal detection).
- `app/client/`: the tray app (WPF), notifications, live transfer speed display, the send window, the Wi-Fi window, Apple ID log export, Chinese/English UI.
- `app/shellext/`: the Windows 11 context-menu handler.
- `installer/`: the Inno Setup installer, the on-PC driver signing, TAP setup, diagnostic report (`report.ps1`), BLE beacon (`airdrop-beacon.ps1`), and uninstall.

## License

nekodrop as a whole is **GPL-2.0** (see [LICENSE](../LICENSE)), because `iwxradio/` derives from itlwm/ForbiddenItlwm.

- `if_iwxreg.h`: dual BSD/GPL-2.0.
- `driver/regproxy` and the AirDrop engine: keep winawdl's MIT license.
- `nekodrop-radio-rtl.exe` (`raph559/winawdl` `radio/` + `raph559/devourer`): GPL-2.0 (`licenses\devourer-GPL-2.0.txt`).
- `awdld`: GPL-3.0-or-later, from winawdl/OWL. It is a separate program talking over a pipe.
- The Quick Share worker (`quickshare\`): upstream quickshare-cli-py is MIT. It is a separate program talking over stdin/stdout, off by default.
- The Huawei Share worker (`huaweishare\`): GPL-3.0-only, anDrop's Huawei Share code plus nekodrop's Windows adaptation. It is a separate program talking over stdin/stdout, off by default.
- iwlwifi firmware: Intel's redistribution license (`licenses\iwlwifi-firmware.txt`).
- Wintun and TAP-Windows: their own licenses.

The installer copies every license into `licenses\`.
