---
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
- rust/crates/nekodrop-core/**
categories:
- correctness
- editorial
---
core/src/transport.rs 按设置选择进程与事件前缀。MTA v2 和 mtav1 分开，不能因同一手机的 BLE 广播推断实际传输协议（#608、#629）；#621 的 rxStage 是 v1 接收阶段。小米 Lyra、Quick Share、LocalSend 都有独立 crate。#601 是 LocalSend 的目录层级问题；本机 53317 被占用时，内置接收和发送/发现不应一概视作不可用。统一 engine 路径有 standalone 回退；Huawei Share 的 GPL-3.0-only crate 与 plugin-host 是独立程序。
