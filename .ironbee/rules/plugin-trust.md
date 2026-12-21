---
kind: check
paths:
- rust/crates/nekodrop-plugin-host/**
- rust/crates/nekodrop-plugin-sdk/**
- rust/crates/nekodrop-contracts/src/*manifest.rs
- rust/crates/nekodrop-contracts/src/service_protocol.rs
- rust/crates/nekodrop-core/src/plugin*.rs
- rust/crates/nekodrop-core/src/modules.rs
- rust/crates/nekodrop-core/src/store.rs
- rust/crates/nekodrop-core/src/sandbox.rs
- rust/crates/nekodrop-win-platform/src/sandbox.rs
- rust/crates/nekodrop-win-platform/src/ble/plugin.rs
- rust/crates/nekodrop-service/src/radio_plugin_host.rs
- rust/crates/nekodrop-service/src/control_parser.rs
- rust/crates/nekodrop-gpui/src/plugin_views.rs
- rust/crates/nekodrop-gpui/src/shop.rs
- rust/crates/nekodrop-gpui/src/module_fields.rs
- rust/crates/nekodrop-gpui/src/apps.rs
- rust/crates/nekodrop-gpui/src/live.rs
- rust/crates/nekodrop-gpui/src/live/plugin_tests.rs
- rust/crates/nekodrop-desktop/src/desktop/plugins*.rs
- rust/crates/nekodrop-desktop/src/desktop/store_shared.rs
- '*/radio.json'
- sdk/**
- plugins/**
- docs/PLUGINS.md
- scripts/pack-plugin.ps1
categories:
- correctness
- security
---
对照 manifest、NPP schema、宿主动作分派及 SDK，检查老插件默认行为与新增权限。未知动作和未授权能力不得放行。声明权限不等于用户已同意；ANCS 需核对 API、Bluetooth、单独授权及版本变更。检查安装/升级/移除是否保持签名、哈希、来源、路径隔离、AppContainer 和最小文件授权；radio 插件进入服务的信任条件与普通 UI 插件不同。
