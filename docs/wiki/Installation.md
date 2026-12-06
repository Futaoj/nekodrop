# 安装

简体中文 · [English](Installation-en)

## 装之前确认三件事

1. **系统**：Windows 10 2004（19041）及以上，或 Windows 11，64 位。更老的 Windows 10（如 1903）装不了，因为驱动需要 2004 才有的 UMDF 2.31；建议升级到 Windows 10 22H2（[#154](https://github.com/zheznanohana/nekodrop/issues/154)）。
2. **网卡**：在 [支持的网卡](Supported-Cards) 列表里。不在列表里的话，安装程序会在“网卡”这一步停下并告诉你原因。
3. **蓝牙**：打开，并且能正常使用。没有蓝牙，iPhone 基本看不到电脑。

建议安装前先建一个 Windows 系统还原点：开始菜单搜索“创建还原点”。

## 安装步骤

1. 打开 [Releases 下载页](https://github.com/zheznanohana/nekodrop/releases/latest)，下载 `nekodrop-<版本>-setup.exe`。
2. 双击运行。如果 Windows SmartScreen 弹出“已保护你的电脑”，点 **更多信息 → 仍要运行**。
   - 安装包由 SignPath Foundation 签名，但目前用的还是测试证书，所以仍会有这个提示。所有程序都由开源仓库构建。
3. 一路下一步。安装程序需要管理员权限。
4. 装完后托盘里会出现一只 **紫色小猫**。点它打开小面板，确认 **允许接收** 已打开。

## 安装程序做了什么

知道这些，后面遇到现象会更好理解：

- 把程序复制到 `C:\Program Files\nekodrop`。
- **在你这台电脑上**生成一个代码签名证书，用它签名并信任那个很小的“寄存器代理”驱动，然后**立刻删除私钥**。这个证书以后再也签不了任何别的东西。这样做不需要关安全启动，也不需要开 Windows 测试模式。
- 创建一块名叫 **nekodrop** 的虚拟网卡（TAP-Windows，OpenVPN 签名）。同时模式下 Windows 就是通过它上网的，Windows 会把它当成一块“有线网卡”。
- 添加入站防火墙规则：AirDrop 用的规则只允许本地链路地址（TCP 8771-8779、18771-18779、28771-28779 和 mDNS 的 UDP 5353）；安卓互传、小米互传、LocalSend、Quick Share、华为分享用的规则只允许本地子网。安装程序还会删除拦截 nekodrop 的旧“阻止”规则（[#277](https://github.com/zheznanohana/nekodrop/issues/277)）。
- 安装并启动后台服务 **NekoDropService**，开机自动运行。
- 在开始菜单添加三个快捷方式（v2.7.8 起收在同一个 **nekodrop** 文件夹里）：**nekodrop**、**nekodrop - restore Windows Wi-Fi**（一键还原 Windows Wi-Fi）、**nekodrop - diagnostic report**（生成诊断报告）。

## 第一次启动会发生什么

默认模式是 **同时上网和 AirDrop（推荐）**。在支持这个模式的网卡上：

- nekodrop 会从厂商驱动手里接管网卡，然后**自动连回 Windows 原来连着的 Wi-Fi**（它会从 Windows 读出网络名和密码，不用重新输入）。
- 之后 **Windows 任务栏的 Wi-Fi 图标会消失**，这是正常的。以后换 Wi-Fi，请用 nekodrop 托盘菜单里的 **Wi-Fi…** 窗口。
- 中间会断网几秒钟。

如果你的网卡 [只支持按需](Supported-Cards)（BE200、MT7921、MT7927 和所有 Realtek），或者当前 Wi-Fi 类型同时模式不支持（企业网、WEP/TKIP 等），nekodrop 会自动改用 **传文件时临时接管网卡**，Windows 的 Wi-Fi 照常可用。

不确定选哪个模式？看 [两种模式](Modes-Concurrent-vs-On-Demand)。

## 为什么有些功能没看到

从 v2.7.4 起，**新安装只打开 AirDrop 和雷达视图**，其他功能都是可选模块：安卓互传、LocalSend、Quick Share、中继、主题、拖拽悬浮窗、列表和网格视图等。到 **设置 → 插件** 点「安装」，再点「应用更改」即可，不用另外下载。从旧版升级的话，原来打开的功能会保留。详见 [插件、商店与主题](Plugins-Store-and-Themes)。

## 界面语言

支持简体中文、English、繁體中文、日本語、한국어、Français、Español、Русский、Українська，在 **设置 → 常规 → 语言 / Language** 里切换。翻译有问题可以到 [Crowdin](https://crowdin.com/project/nekodrop) 帮忙改进。

## 装好了，然后呢

- 收发文件：见 [收发文件](Sending-and-Receiving)。
- iPhone 看不到电脑：先把 iPhone 的 AirDrop 设为 **所有人（10 分钟）**，再看 [常见问题](FAQ-and-Troubleshooting)。
- 想撤回：开始菜单 → **nekodrop - restore Windows Wi-Fi**，见 [卸载与恢复](Uninstall-and-Restore-Wi-Fi)。

## 升级

nekodrop 会自己检查更新并提示你，点「更新」即可，不用先卸载旧版。详见 [更新与发布通道](Release-Channels)。
