---
kind: check
paths:
- rust/crates/nekodrop-airdrop/**
- rust/crates/nekodrop-mta/**
- rust/crates/nekodrop-mtav1/**
- rust/crates/nekodrop-xiaomi/**
- rust/crates/nekodrop-localsend/**
- rust/crates/nekodrop-huaweishare/**
- rust/crates/nekodrop-quickshare/**
- rust/crates/nekodrop-transfer/**
- rust/crates/nekodrop-engine/**
- rust/crates/nekodrop-core/src/transport.rs
- rust/crates/nekodrop-win-platform/src/ble/**
- docs/rust-transport-rpc.md
- scripts/build-awdl.ps1
- scripts/patch-awdl.py
- scripts/awdl/**
- radiocommon/include/awdl*.h
- rust/crates/nekodrop-contracts/**
- rust/crates/nekodrop-service/**
- sdk/protocol/**
categories:
- correctness
- security
---
对照旧对端和新对端的实际消息序列，检查字段类型、默认值、未知字段、单位、协议版本协商、ID/请求前缀、超时和取消。变更发现、可见性或接收时要核对联系人/关闭策略、去重及错误归属；不因看到 BLE 广播就断言已连接或选中了同一协议。检查文件名、目录层级、大小、解包限额、重复文件与部分写入处理，不可越出接收目录。
