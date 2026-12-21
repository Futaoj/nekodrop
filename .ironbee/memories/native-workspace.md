---
categories:
- correctness
- editorial
---
v3.6.0 的主客户端是 Rust GPUI。rust/Cargo.toml 的 workspace 管理多 crate；nekodrop-gpui 依赖 core、contracts、transfer、win-platform、win-shell 等；service 依赖 contracts 而非 GPUI。core 负责设置和传输编排；transfer 是共享传输层。engine 是多入口程序，不等同于 UI。app/ 留有旧 C#，但 app/client/Locales 仍被 Rust 读取；ui/ 与 nekodrop-desktop 是另一套 Tauri 路径。依据：各 crate 的 Cargo.toml、docs/ARCHITECTURE.md、scripts/build-rust-client.ps1。
