# NekoDrop 的 MT7925 E138 移植

本分支把 Airdrop for Windows 的专用 MT7925 驱动、无线进程和固定信道 AWDL 实现接入 NekoDrop 2.2.13。日常收发仍从 NekoDrop 托盘和资源管理器进入。当前交付只做了编译与打包，实机发现、双向传输及驱动恢复均待验证。

## 安装和使用

1. 在设备管理器中打开 MT7925 的「属性 → 详细信息 → 硬件 ID」。本版匹配 `PCI\VEN_14C3&DEV_7925&SUBSYS_E138105B&REV_00`。
2. 使用 Windows 11 x64 build 26100 或更高版本。实验性内核驱动需要 Windows 当前这一次启动已启用测试签名。安装程序会检查运行环境。若用原开发版在跑无线会话，先正常结束会话并退出托盘。
3. 运行本分支生成的安装包。它与常规 NekoDrop 共用应用和 Windows 服务，安装属于替换当前运行版本。安装脚本会在本机签名并预置专用驱动。
4. 从托盘打开 NekoDrop，打开接收，或用发送窗口选文件。此卡采用按需模式，占用时普通 Wi-Fi 会中断。需要同时联网时可使用以太网或另一张网卡。iPhone 端打开 Wi-Fi、蓝牙，首次联调可选择「所有人，10 分钟」。
5. 需要手动交还网卡时，使用开始菜单的「nekodrop - 恢复 Windows Wi-Fi」。恢复目标是这张卡的原厂 Windows 网络驱动。安装与恢复共用的诊断信息在 `%ProgramData%\nekodrop`。

## 无线配置

| 项目 | 本版配置 |
|---|---|
| 无线链路 | 固定信道 6，20 MHz，单空间流，长保护间隔 |
| 发射功率 | 请求上限 6 dBm。启动时还要应用该设备的固件监管表、CLC 和 ACPI SAR 限制 |
| 固件 | linux-firmware 提交 `5a3f625f2e9d9f70134af2340d82af3f19ae6891` 的 MT7925 PATCH 与 RAM，载入时校验 SHA-256 |
| 进程 | `nekodrop-radio-mt7925.exe` 通过 winawdl v3 管道连接 `awdld-mt7925.exe`，由 Wintun 的 `awdl0` 承载 NekoDrop 文件收发 |

## 从源码构建

沿用 NekoDrop 的 .NET 8 SDK、Visual Studio C++、Windows SDK/WDK 和 MinGW-w64 工具链。仓库根目录下执行 `.\scripts\fetch-deps.ps1` 后，`.\scripts\build-installer.ps1` 可生成整包。只编译新原生组件时，依次执行 `.\scripts\build-mt7925.ps1` 和 `.\mt7925\build-awdl.ps1`，产物位于 `build\mt7925`。完整构建脚本保留项目原有的自检步骤。

无线及内核代码来自 Dy1an-Zou 的提交 `74606871b001bdba5e447f84a43bb96124fb495a`。上游的实机记录对应 `60001A3B`。本分支针对 E138 使用独立的硬件匹配、固件、运行参数和驱动切换流程。[上游项目](https://github.com/Dy1an-Zou/Airdrop-for-Windows/tree/74606871b001bdba5e447f84a43bb96124fb495a)

各组件保留原许可。[内核 BSD-3-Clause-Clear](driver/LICENSE) · [无线进程 GPL-2.0](radio/LICENSE) · [AWDL 与 OWL GPL-3.0](awdl/LICENSE) · [radiotap ISC](upstream/owl/radiotap/COPYING)
