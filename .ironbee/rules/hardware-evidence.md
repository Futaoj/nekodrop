---
kind: check
paths:
- iwxradio/**
- mtkradio/**
- mtradio/**
- rtw89radio/**
- radiocommon/**
- driver/**
- rust/crates/nekodrop-service/src/card*.rs
- rust/crates/nekodrop-service/src/config.rs
- rust/crates/nekodrop-service/src/process_runner.rs
- rust/crates/nekodrop-service/src/radio_*.rs
- rust/crates/nekodrop-service/src/supervisor*.rs
- rust/crates/nekodrop-service/src/tap_mac.rs
- rust/crates/nekodrop-contracts/src/radio_manifest.rs
- rust/crates/nekodrop-core/src/firmware.rs
- sdk/protocol/npp-radio-v1.schema.json
- rust/crates/nekodrop-gpui/src/hardware.rs
- scripts/build-radio*.ps1
- scripts/patch-radio-*.py
- scripts/patches/*8821cu*.patch
- scripts/driver-settings.ps1
- scripts/take-card.ps1
- app/service/Card*.cs
- app/service/Radio/**
- app/service/RadioLaunchDump.cs
- installer/install.ps1
- installer/report.ps1
- installer/restore.ps1
- docs/COMPATIBILITY*.md
- docs/ADDING-A-CARD.md
- docs/CARDS*.md
- docs/AX201-SOF.md
- docs/BE200.md
- docs/MT79*.md
- docs/RTL8922AE.md
- README.md
categories:
- correctness
---
仅在本次修改影响设备匹配、固件、参数、模式或支持声明时，按实际 PCI/USB ID、SUBSYS 或 MI 追踪 card_catalog.rs → radio_backends.rs → 对应 radio、INF、安装/报告/恢复与兼容表。核对 core/src/firmware.rs 的下载或内嵌选择；没有外部固件不等于不支持。改公共头文件先找真实调用方，不按目录、命名空间或加载的厂商记忆推断受影响型号。
区分自动匹配与手选、按需与并发、实验与稳定。仅对本次引入的分歧给出具体设备和误选结果；编译、离线自检、单向传输不能证明双向或稳定共存。
