---
paths:
- rust/crates/nekodrop-gpui/**
- rust/crates/nekodrop-desktop/**
- rust/crates/nekodrop-win-shell/**
- ui/**
- app/client/Locales/**
- crowdin.yml
- rust/crates/nekodrop-core/src/l10n*.rs
categories:
- correctness
- editorial
---
GPUI 导航同时有内置入口和 apps::Registry 页面。#632 以稳定 ID 保存顺序，主页固定；短按、提前移动、长按后拖动与松手是不同状态。live.rs、navigation.rs 和 apps.rs 是检查入口；演示页不代表已完成硬件联调。core/src/l10n.rs 和 l10n_strings.rs 与 app/client/Locales 共用资源，支持 zh、zh-Hant、en、fr、es、ja、ko、ru、uk。Crowdin 配置在 crowdin.yml。
