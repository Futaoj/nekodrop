---
name: adapter-review
description: 新增适配器、设备匹配、固件选择、工作模式、驱动交还或兼容声明变化时使用。
---
## 触发条件
新增适配器、设备匹配、固件选择、工作模式、驱动交还或兼容声明变化时使用。

## 重点文件
docs/ADDING-A-CARD.md、docs/COMPATIBILITY.md、.agents/skills/add-wifi-card/SKILL.md、rust/crates/nekodrop-service/src/{card_catalog,radio_backends,radio_launch_dump,supervisor_handback}.rs、driver/regproxy/winawdl_regproxy.inf、driver/winusb/nekodrop_winusb.inf、对应的 radio.json、nekodrop-core/src/firmware.rs、installer/{install,report,restore}.ps1。

## 检查步骤
1. 将 PR 的完整 VEN/DEV/SUBSYS/REV 或 VID/PID/MI 与目录逐项对照。记录近邻设备命中哪个分支；手动 profile 不得变成所有同名设备的默认档案。
2. 从 ChipKind 跟到固件、可执行文件和启动参数。对照 blobs_for_vid_pid，区分 EMBEDDED_SET、按需下载与未知 ID。核对实际构建脚本和打包产物；Realtek 的 rtl 补丁链与 rtw89radio 是两条路径。PCI 与 USB 分开检查；同时比对英文与中文兼容表，区分试验和稳定支持。
3. 追踪接管失败、部分初始化、重试耗尽、退出和睡眠恢复。核对交还的是原设备与原驱动，其他网卡仍能使用。
4. 若涉及支持表，核对修改相关的正反例：如 14C3:0717 与五位 DEV_07171，或 USB 0BDA:C820 的 MI_02 与 MI_00。比较 install/report 的 Classify-WifiCard 与安装门禁。恢复另查 Resolve-RestoreTargetDevice：已绑定设备优先，再看 $SupportedIntelIds、$KnownCatalogIds、$KnownUsbCatalogIds 和 $VendorProfiles。只追踪改动的 ID 和别名，不要求恢复目录与诊断表逐行相同。

## 风险判断
误匹配、错误固件、不能恢复原厂驱动优先于性能差异。只看到广播或日志 ready 不能证明双向可传。

## 建议测试
按改动选择云端 plans_exact_minimal_blobs_per_card、parses_all_repo_radio_manifests、对应 radio 离线自检或安装器自检。若启动参数变化，查 build.yml 的 pr-dotnet-parity 是否实际比较了 C# 与 Rust 的 --dump-radio-launches；无关 C# 不要求同步。需实机：目标卡及相邻 ID 对照，按需双向、支持时并发、取消/重启/休眠和交还，记录原厂驱动状态。不要自动接管设备。
