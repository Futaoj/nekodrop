---
paths:
- rust/crates/nekodrop-plugin-host/**
- rust/crates/nekodrop-plugin-sdk/**
- rust/crates/nekodrop-contracts/src/*manifest.rs
- rust/crates/nekodrop-core/src/plugin*.rs
- rust/crates/nekodrop-core/src/modules.rs
- rust/crates/nekodrop-core/src/store.rs
- rust/crates/nekodrop-win-platform/src/sandbox.rs
- rust/crates/nekodrop-service/src/radio_plugin_host.rs
- rust/crates/nekodrop-gpui/src/plugin_views.rs
- rust/crates/nekodrop-gpui/src/shop.rs
- sdk/**
- plugins/**
- docs/PLUGINS.md
- scripts/pack-plugin.ps1
- rust/crates/nekodrop-gpui/**
categories:
- correctness
- editorial
---
普通模块以 plugin.json 描述，NPP 用户协议和 radio 协议有不同 schema。core/src/plugin_installer.rs、store.rs 负责安装与来源；plugin_host.rs 映射动作到权限，win-platform/src/sandbox.rs 提供 AppContainer、JobObject 与文件授权。contracts/src/plugin_manifest.rs 将 ANCS 限于 API 3、Bluetooth 与对应版本授权。模块声明的 UI 页面不等同于原生服务能力。service/src/radio_plugin_host.rs 另管 radio 插件；官方目录签名和用户添加的来源不是同一信任级别。
