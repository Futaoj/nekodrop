---
paths:
- rust/crates/nekodrop-service/**
- rust/crates/nekodrop-win-platform/**
- rust/crates/nekodrop-win-shell/**
- rust/crates/nekodrop-contracts/**
- driver/**
- installer/**
- scripts/build-installer.ps1
- scripts/build-rust-client.ps1
- rust/crates/nekodrop-gpui/**
- rust/crates/nekodrop-desktop/**
- rust/crates/nekodrop-win-shell/**
- ui/**
- app/client/Locales/**
- crowdin.yml
- rust/crates/nekodrop-core/src/l10n*.rs
- README.md
- docs/COMPATIBILITY*.md
categories:
- correctness
- editorial
---
installer/nekodrop.iss 指定 x64compatible、MinVersion=10.0.19041、管理员安装。Windows 10/11 桌面端支持与 iOS、macOS、Android 等对端互操作是两件事；LAN 协议、AirDrop 网卡适配和驱动安装也分别有条件。#318 的 18362、#395 的 LAN-only 是提案而非此基线承诺。CI 使用的 Windows runner 不能证明老系统、ARM 原生驱动或具体硬件可用。
