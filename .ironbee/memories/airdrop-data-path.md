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
- scripts/patch-awdl.py
- scripts/awdl/**
- iwxradio/**
- mtkradio/**
- mtradio/**
- rtw89radio/**
- radiocommon/**
- driver/**
- rust/crates/nekodrop-service/**
categories:
- correctness
- editorial
---
BLE 参与发现、唤醒和可见性筛选；AWDL 的时隙、信道和帧收发不是 BLE 传文件。docs/ARCHITECTURE.md、scripts/build-awdl.ps1 描述服务、radio 与 awdld 分工。nekodrop-airdrop/src 的 mdns、sender、receiver、http 和解包模块负责对端发现及传输。#613 涉及关闭发现及仅联系人策略。README 记录部分 Apple C 系列基带设备不稳定，原因未明，不能把基带写成已证实根因。
