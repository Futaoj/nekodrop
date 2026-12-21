---
name: adapter-review
description: 新增适配器、设备匹配、固件选择、工作模式、驱动交还或兼容声明变化时使用。
---
## 触发条件
新增适配器、设备匹配、固件选择、工作模式、驱动交还或兼容声明变化时使用。

## 重点文件
docs/ADDING-A-CARD.md、docs/COMPATIBILITY.md、.agents/skills/add-wifi-card/SKILL.md、rust/crates/nekodrop-service/src/{card_catalog,radio_backends,radio_launch_dump,supervisor_handback}.rs、driver/regproxy/winawdl_regproxy.inf、driver/winusb/nekodrop_winusb.inf、各后端 radio.json。

## 检查步骤
1. 将 PR 的完整 VEN/DEV/SUBSYS/REV 或 VID/PID/MI 与目录逐项对照。记录近邻设备命中哪个分支；手动 profile 不得变成所有同名设备的默认档案。
2. 从 ChipKind 跟到固件、可执行文件、参数、启动能力和安装包。PCI 与 USB 分开检查；同时比对英文与中文兼容表，区分试验和稳定支持。
3. 追踪接管失败、部分初始化、重试耗尽、退出和睡眠恢复。核对交还的是原设备与原驱动，其他网卡仍能使用。
4. 若涉及支持表，列一对正负例：如 14C3:0717 与五位 DEV_07171，或 USB 0BDA:C820 的 MI_02 与 MI_00。分别追踪 installer/install.ps1、installer/report.ps1 的 Classify-WifiCard 和实际选择分支；Intel 再核 installer/restore.ps1。只要求本次涉及的 ID 与别名。

## 风险判断
误匹配、错误固件、不能恢复原厂驱动优先于性能差异。只看到广播或日志 ready 不能证明双向可传。

## 建议测试
建议云端 service mock、radio launch dump、对应 radio 离线自检和安装器自检。需实机：目标卡及相邻 ID 对照，按需双向、支持时并发、取消/重启/休眠和交还，记录原厂驱动状态。不要自动接管设备。
