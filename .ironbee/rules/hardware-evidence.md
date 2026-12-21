---
kind: check
paths:
- iwxradio/**
- mtkradio/**
- mtradio/**
- rtw89radio/**
- radiocommon/**
- driver/**
- rust/crates/nekodrop-service/**
- rust/crates/nekodrop-contracts/**
- scripts/build-radio*.ps1
- installer/*.ps1
- docs/COMPATIBILITY*.md
- docs/ADDING-A-CARD.md
- README.md
categories:
- correctness
---
仅在实际改变检测、能力、参数或支持声明时，对照完整 PCI/USB ID、子系统/接口及固件族，检查 card_catalog、radio_backends、radio.json、INF、安装器和兼容表是否一致。验证自动识别与手选、On-Demand 和 Concurrent 的界限。不能仅凭市场名称或邻近芯片推断能力。区分编译通过、离线数据、单向收发、双向传输和稳定共存；不要把未实测写成不支持或已稳定。
