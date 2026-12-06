# 工作原理

简体中文 · [English](How-It-Works-en)

这一页先用一个比喻讲清楚，再往下讲技术细节。只想会用的话，看完第一节就够了。

## 一句话版本

> 苹果设备之间传 AirDrop，用的是一种叫 **AWDL** 的“无线方言”，再加上**蓝牙**打招呼。Windows 的网卡驱动不会这种方言。nekodrop 的做法是：**暂时把网卡的“司机”换成自己**，由自己来开这张网卡，让它能说 AWDL；不用的时候，再把网卡还给 Windows 原来的司机。

由此可以直接推出用户最常遇到的几个现象：

| 现象 | 原因 |
|---|---|
| 同时模式下 Windows 的 Wi-Fi 图标没了、热点开不了 | 网卡的“司机”换成了 nekodrop，Windows 看不到无线网卡了。上网改走 nekodrop 的虚拟网卡 |
| 按需模式下传文件时断网 | 网卡被临时借走，Windows 暂时没有网卡 |
| 蓝牙关了 iPhone 就看不到电脑 | AirDrop 先靠蓝牙打招呼，才会切到 Wi-Fi 传文件 |
| 只有特定网卡能用 | nekodrop 要为每种芯片单独写一个“司机”（驱动程序） |
| 有的网卡同时模式只能连 5 GHz | 这些芯片在 nekodrop 的驱动下 2.4 GHz 发不出需要确认的帧 |
| 路由器和 AirDrop 不在同一信道时变慢 | 一张网卡同一时刻只能在一个信道，要来回切换 |

## 整体结构

```
 nekodrop.exe（托盘程序，在你的用户会话里运行）
   │  · 界面、通知、右键「用 nekodrop 发送」
   │  · AirDrop 引擎（Python）、蓝牙信标
   │  · 可选模块：安卓互传 / 小米互传 / LocalSend / Quick Share / 华为分享（实验性）
   │  · 第三方模块：各自在 Windows 沙盒（AppContainer）里运行
   │
   │  JSON 管道
   ▼
 NekoDropService（后台服务，SYSTEM 权限）
   · 接管 / 归还网卡，管理 Wi-Fi，看门狗（哪个进程停了就重启哪个）
   │
   ├── 用户态 radio 驱动（每种芯片一个）
   │     ├ 接口 0：AWDL（AirDrop 用）
   │     └ 接口 1：普通 Wi-Fi，连你的路由器（只在同时模式、且网卡支持时）
   │           │
   │           └──► 桥接到 “nekodrop” 虚拟网卡（TAP）── Windows 用它上网
   │
   ├── awdld（AWDL 协议）──► awdl0 虚拟网卡（IPv6）── AirDrop 引擎在上面收发文件
   │
   └── 寄存器代理驱动（UMDF，很小）── 把网卡的寄存器和中断交给上面的 radio
```

## 一层一层看

### 1. 寄存器代理驱动：换掉“司机”

安装时，nekodrop 在你的电脑上本地签名了一个非常小的 **UMDF 用户态驱动**（寄存器代理）。接管网卡时，服务让网卡改用这个代理驱动，而不是 Intel / MediaTek / Realtek 的原厂驱动。

代理驱动本身几乎什么都不做：它只是把网卡的寄存器和中断“递”给一个普通的用户态程序。**nekodrop 自己的代码不在 Windows 内核里运行**，所以不需要关闭安全启动，也不需要开 Windows 测试模式。出了问题，最坏也只是网卡暂时不工作，用 [一键还原](Uninstall-and-Restore-Wi-Fi) 就能把原厂驱动换回来。

> 这也意味着：**一张卡同一时间只能有一个驱动**。代理驱动接管时，Windows 的原厂 Wi-Fi 驱动就没在运行，Windows 的 Wi-Fi 列表自然就消失了。

### 2. 用户态 radio：nekodrop 自己的网卡驱动

真正驱动网卡的是一个普通程序（radio），每种芯片家族一个：

| radio | 程序名 | 负责的网卡 | 来源 |
|---|---|---|---|
| `iwxradio` | `nekodrop-radio.exe` | Intel AX200 / AX201 / AX210 / AX211 / AX411 / AX203 / 9560、BE200 / BE201（实验性） | 移植自 OpenBSD / itlwm 的 `iwx` 驱动（ForbiddenItlwm） |
| `mtradio` | `nekodrop-radio-mt.exe` | MediaTek MT7902、MT7925 / AMD RZ717、MT7927 / AMD RZ738 | 从 Linux `mt76` 移植到用户态 |
| `mtkradio` | `nekodrop-radio-mtk.exe` | MediaTek MT7922 / AMD RZ616、MT7921 / AMD RZ608 | 从 Linux `mt76` 移植到用户态 |
| devourer | `nekodrop-radio-rtl.exe` | Realtek RTL8852CE、RTL8852BE | 基于 winawdl / devourer |
| `rtw89radio` | `nekodrop-radio-rtw89.exe` | Realtek RTL8922AE | 从 Linux `rtw89` 移植到用户态 |

radio 会加载网卡固件，通过用户态 DMA 和网卡交换数据，然后在同一张卡上开两个“接口”：

- **接口 0：AWDL**。监听和发送苹果的 AWDL 帧。AirDrop 一般在信道 6、44 或 149 上。
- **接口 1：普通 Wi-Fi 客户端**。像普通电脑一样连你的路由器，支持 WPA2（四次握手等）。**只有部分 radio 有这个能力**：Intel（BE200 除外）和 MT7902 / MT7925 / MT7922 有；Realtek、MT7921、MT7927 和 BE200 目前没有或暂时关闭，所以它们只能按需运行。

服务会读取每张卡的能力清单（`CardCatalog`）：卡不支持同时联网，就自动按需运行；卡的 Wi-Fi 客户端不支持 2.4 GHz（MediaTek 这几张），同时模式就只连路由器的 5 GHz。

### 3. awdld：说 AWDL

`awdld`（基于开源的 OWL，Open Wireless Link）实现了苹果的 AWDL 协议：和附近的苹果设备同步“什么时候在哪个信道见面”，并把这条无线直连做成一块 IPv6 虚拟网卡 **awdl0**。

### 4. AirDrop 引擎：传文件

一个 Python 程序（随安装包附带 Python，不用你装）在 awdl0 上实现 AirDrop 本身：用 mDNS 发现设备，用 HTTPS（默认 8771 端口）走 `/Discover`、`/Ask`、`/Upload` 流程，边收边解包写盘。

### 5. 蓝牙：打招呼

AirDrop 在 Wi-Fi 传输之前先用**低功耗蓝牙（BLE）**：

- iPhone 打开分享面板时会发蓝牙广播，告诉附近“我想 AirDrop”。按需模式下，nekodrop 托盘程序就是靠被动监听这个广播，才知道该去接管网卡的。
- 电脑也会发蓝牙信标“叫醒”附近的 iPhone，让它进入 AirDrop 监听状态、列出这台电脑。发完大文件后还会再脉冲一次。

所以**蓝牙必须开着并能正常工作**。如果 Windows 没能发出蓝牙广播，雷达上会显示「Windows 未能启动蓝牙广播。检查蓝牙是否开启，或在对方打开 AirDrop 分享面板。」

### 6. 上网：nekodrop 虚拟网卡

同时模式下，接口 1 收发的数据被桥接到名叫 **nekodrop** 的 TAP 虚拟网卡。Windows 把它当成一块有线网卡，自己用 DHCP 拿地址。所以：

- 网络图标显示“有线”；
- 代理软件（如 FlClash / mihomo 的 TUN）可能需要把出口网卡设为 `nekodrop`，可以用「Clash TUN 联动」模块自动处理，见 [常见问题](FAQ-and-Troubleshooting)；
- 默认沿用电脑原来的无线网卡 MAC 地址，路由器看到的还是原来的设备。

## 为什么会慢、为什么要分时

一张网卡同一时刻只能待在一个信道上。如果你的路由器在 5 GHz 的信道 36，而 AirDrop 在 149，网卡就得在两个信道之间来回跳：一部分时间陪路由器，一部分时间陪 iPhone。这就是：

- 同时模式下 AirDrop 和上网都比“独占”时慢；
- 路由器和 AirDrop 在同一信道时最快（文档里的 53 MB/s 是在 Intel AX201 上、开高吞吐模式实测的）；
- **设置 → 网卡与高级 → 实验性功能** 里有一个「Wi-Fi 和 AirDrop 不在同一信道时按苹果的方式分时」，照 macOS 的做法告诉 iPhone 电脑什么时候不在，某些机器上能解决“连上 Wi-Fi 后 AirDrop 就不行了”（[#35](https://github.com/zheznanohana/nekodrop/issues/35)）。

## 可选模块和沙盒

安卓互传、主题、悬浮窗等功能都做成了可以加装、卸掉的模块。nekodrop 自带的模块随安装包一起提供；别人写的第三方模块运行在 Windows 沙盒里，只能使用安装时列出的权限。详见 [插件、商店与主题](Plugins-Store-and-Themes)。

## 归还网卡

关闭 AirDrop、切到按需空闲、退出、卸载或运行一键还原时，服务会停掉 radio，让网卡重新绑定厂商原来的驱动，并把 Windows 保存的 Wi-Fi 网络恢复回去。Windows 随后自己重新连接 Wi-Fi。

## 想看更多

- 仓库里的 [全景架构](https://github.com/zheznanohana/nekodrop/blob/main/docs/ARCHITECTURE.zh-CN.md)、[工作原理与构建](https://github.com/zheznanohana/nekodrop/blob/main/docs/HOW-IT-WORKS.zh-CN.md)
- 驱动、DMA 与风险：[DESIGN.md](https://github.com/zheznanohana/nekodrop/blob/main/docs/DESIGN.md)
- 多网卡架构：[HARDWARE.md](https://github.com/zheznanohana/nekodrop/blob/main/docs/HARDWARE.md)
- 上游代码来源与许可证：[致谢](https://github.com/zheznanohana/nekodrop/blob/main/docs/CREDITS.zh-CN.md)
