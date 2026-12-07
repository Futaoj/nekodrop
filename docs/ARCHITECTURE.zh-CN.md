# 全景架构

[English](ARCHITECTURE.md) · 简体中文 · [返回 README](../README.md) · [工作原理](HOW-IT-WORKS.zh-CN.md)

下图展示了 nekodrop 在 Windows 上的完整四层结构：周边六种互传协议的设备；用户态客户端里的模块层、协议主机、第三方模块和跨生态中继；虚拟网卡与系统服务（按厂商统一的无线电后端）；以及底层 5 个纯用户态无线电程序和 UMDF 寄存器代理。

```mermaid
flowchart TB
    subgraph Peers["周边设备 · 六种互传协议"]
        direction LR
        Apple["Apple 设备<br/>iPhone · iPad · Mac<br/>原生 AirDrop（AWDL + BLE）"]
        Android["安卓互传联盟机型<br/>OPPO · 一加 · 真我等<br/>MTA v2（BLE + 局域网）"]
        Xiaomi["小米 / 澎湃 OS 设备（实验性）<br/>小米互传（局域网）"]
        QsPeer["Quick Share 设备（实验性）<br/>Pixel · 三星等"]
        HwPeer["华为 / 鸿蒙设备（实验性）<br/>华为分享（局域网）"]
        LocalSend["全平台设备<br/>LocalSend v2（mTLS 局域网）"]
    end

    subgraph Store["插件商店（GitHub）"]
        direction LR
        Official["nekodrop-store 官方商店<br/>PR 审核后上架 · index.json 签名（ECDSA P-256）"]
        Sources["用户添加的来源<br/>任意模块仓库 / 目录仓库（未审核）"]
    end

    subgraph Client["用户会话 · nekodrop.exe（C# WPF）"]
        direction TB
        UI["交互入口<br/>雷达 / 列表 / 网格 · 托盘 · 右键菜单 · 访达窗口 · 通知"]
        Modules["模块层（统一 plugin.json 格式）<br/>设置 → 插件：开关自带模块（modules.json）<br/>设置 → 商店：安装 · 更新 · 从文件安装 · 上传到商店"]
        Relay["跨生态规则中继<br/>按设备规则单向 / 双向转发"]
        subgraph Engines["协议引擎"]
            direction LR
            AirDropEng["AirDrop 引擎（Python）<br/>mDNS · HTTPS 8771 · BLE 唤醒<br/>appleid（Rust，仅限联系人）"]
            subgraph Host["ProtocolHost · 打开才加载，关掉即释放，启动前检测能否运行"]
                direction LR
                MtaEng["互传联盟（C#）<br/>BLE + 局域网"]
                LsEng["LocalSend（C#）<br/>UDP / TCP 53317"]
                QsEng["Quick Share<br/>Python 工作进程"]
                HwEng["华为分享<br/>Python 工作进程（anDrop）"]
            end
            MiEng["小米互传（C#）<br/>账号 Lyra 双向 LAN 收发 · 扫码回退"]
            Plugins["第三方模块（PluginHost）<br/>独立进程 · JSON lines<br/>权限强制执行 · 自带设置项"]
        end
        UI --- Modules
        UI --- Relay
        Relay <--> AirDropEng
        Relay <--> Host
        Modules -. "开关 / 安装" .-> Host
        Modules -. "开关 / 安装" .-> Plugins
    end

    subgraph NetSvc["虚拟网络接口与系统服务"]
        direction LR
        Awdl["awdl0 虚拟网卡<br/>Wintun IPv6 · awdld（OWL 协议栈）"]
        Lan["局域网通道（IPv4）<br/>nekodrop TAP 虚拟网卡<br/>或 Windows 原生 Wi-Fi / 有线"]
        Svc["NekoDropService（SYSTEM）<br/>网卡目录 · 并发 / 按需切换 · Wi-Fi 管理 · 看门狗<br/>按厂商统一后端：Intel / MediaTek / Realtek<br/>每种芯片一个芯片模块（启动参数与运行特性）"]
    end

    subgraph Driver["纯用户态无线电与硬件层（默认零内核驱动）"]
        direction TB
        Radio["5 个用户态无线电程序（SHM / 命名管道）<br/>Intel：iwxradio（AX200~AX211 / AX203 / 9560 / BE200）<br/>MediaTek：mtradio（MT7902 / MT7925）· mtkradio（MT7921 / MT7922）<br/>Realtek：devourer（RTL8852BE / CE）· rtw89radio（RTL8922AE），仅 AirDrop"]
        Proxy["UMDF 寄存器代理驱动（winawdl_regproxy）<br/>用户态 DMA · 无需关闭安全启动 / 测试签名"]
        Nic["笔记本自带 PCIe / CNVi 无线网卡<br/>MAC 0：AWDL（ch 6 / 44 / 149）· MAC 1：路由器 Wi-Fi 上网"]
        Radio --> Proxy --> Nic
    end

    Official -->|"验签后列出"| Modules
    Sources -->|"标「未审核」"| Modules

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
    UI -.->|"JSON 命名管道"| Svc

    Awdl <-->|"无锁 SHM"| Radio
    Lan <-->|"以太网桥接（并发模式）"| Radio
    Svc -->|"接管 / 还卡 / 监管"| Radio

    style Peers fill:transparent,stroke:#8b5cf6,stroke-width:1.5px
    style Store fill:transparent,stroke:#ec4899,stroke-width:1.5px
    style Client fill:transparent,stroke:#3b82f6,stroke-width:1.5px
    style Engines fill:transparent,stroke:#60a5fa,stroke-dasharray: 4 3
    style Host fill:transparent,stroke:#94a3b8,stroke-dasharray: 2 2
    style NetSvc fill:transparent,stroke:#10b981,stroke-width:1.5px
    style Driver fill:transparent,stroke:#f59e0b,stroke-width:1.5px
```

## 分层说明

1. **周边设备层**：Apple 原生 AirDrop、安卓互传联盟（MTA v2）、跨平台 LocalSend v2，以及实验性的小米互传、Google Quick Share 与华为分享，统一呈现在同一套雷达和发送窗口中。
2. **用户会话层（`nekodrop.exe`）**：负责界面、资源管理器右键、通知与**规则化跨生态中继**。**模块层**：AirDrop 是核心，其余都是模块，自带模块和第三方模块用同一个 `plugin.json` 格式（[模块制作指南](MODULE-GUIDE.md)）；全新安装只开 AirDrop，在「设置 → 插件」里打开其他模块，升级保留原有功能。**ProtocolHost** 管理互传联盟、LocalSend、Quick Share 和华为分享：协议打开时才创建、关掉就释放，启动前检测本机能否运行（低功耗蓝牙、自带 Python）。Quick Share 与华为分享各起一个独立的 Python 工作进程，通过 JSON lines 通信；华为分享复用 [anDrop](https://github.com/TakeruF/androp) 的华为运行时（GPL-3.0）。**第三方模块**由 `PluginHost` 以独立进程启动，同样走 JSON lines；它能做什么由清单里的权限决定，nekodrop 强制执行，声明的设置项显示在设置里。
3. **插件商店**：官方商店 [`nekodrop-store`](https://github.com/zheznanohana/nekodrop-store) 的模块经维护者审核上架，目录 `index.json` 由 CI 签名，nekodrop 内置公钥验签；用户也可以添加别人的模块仓库（标「未审核」）或从文件安装。
4. **虚拟网络与系统服务层**：`awdld` 通过 Wintun 暴露 IPv6 接口 `awdl0` 跑 AirDrop；其他协议的局域网流量在并发模式下经 `"nekodrop"` TAP 虚拟网卡桥接，在按需/有线模式下直接走 Windows 原生网卡。`NekoDropService` 负责网卡匹配、模式切换、Wi-Fi 管理与看门狗恢复；无线电后端按厂商统一（Intel / MediaTek / Realtek），每种芯片的启动参数和运行特性集中在各自的芯片模块里，只加载本机网卡厂商的后端。
5. **用户态驱动与硬件层**：`winawdl_regproxy`（UMDF）把网卡寄存器与中断映射给用户态无线电进程，默认不运行任何自定义内核驱动。Realtek 两个后端只做 AirDrop（监听与注入），不提供 MAC 1 上网。仓库里另有已搁置的 WiFiCx 内核驱动（`kdriver/`），不在默认路径上。

更多实现细节见 [工作原理](HOW-IT-WORKS.zh-CN.md)、[底层架构设计](DESIGN.md)、[客户端与服务说明](CLIENT.md) 与 [模块规范](PLUGINS.md)。
