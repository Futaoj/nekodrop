---
paths:
- iwxradio/**
- scripts/build-radio.ps1
- scripts/driver-settings.ps1
- docs/AX201-SOF.md
- docs/BE200.md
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
- installer/install.ps1
- installer/report.ps1
- installer/restore.ps1
- docs/COMPATIBILITY*.md
- docs/ADDING-A-CARD.md
- docs/CARDS*.md
categories:
- correctness
- editorial
---
基线：service/src/card_catalog.rs 与 radio_backends.rs。Intel 8086 → Iwx → iwxradio / nekodrop-radio.exe。Qu/QuZ AX201/9560 有 43F0、A0F0、02F0、06F0、34F0、3DF0、4DF0；AX200 为 2723；AX210/211/411 组含 2725、7A70、7AF0、51F0、51F1、54F0、7F70。7A70/7AF0 另有 SoF/HR2 区分。7740、E440、A840、7E40、272B 另有 AX203、BE211、BE201、AX211 Ma、BE200 等档案与变体，不能单凭营销名推断。#627 的非 MLD 调度改动不等于 #617 BE200 固件问题已修复。
