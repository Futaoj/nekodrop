---
kind: check
paths:
- rust/crates/nekodrop-gpui/**
- rust/crates/nekodrop-desktop/**
- rust/crates/nekodrop-win-shell/**
- ui/**
- app/client/Locales/**
- crowdin.yml
- rust/crates/nekodrop-core/src/l10n*.rs
- rust/crates/nekodrop-core/**
- rust/crates/nekodrop-contracts/**
- rust/crates/nekodrop-service/**
categories:
- correctness
- editorial
---
从实际生效的入口到命令、返回值、事件和渲染闭环核对；不能用提示文字代替功能。检查未知/缺省字段、空状态、断线恢复、旧设置迁移和 UI 事件去重。新文案核对 Rust 本地化表、实际载入的语言包和占位参数，不能让缺键、非 ASCII、长文本、缩放或 RTL/LTR 假设造成操作不可达。只在修改对应实现时核对 Tauri IPC 和 TypeScript 类型。
