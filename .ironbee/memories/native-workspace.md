---
categories:
- correctness
- editorial
---
scripts/build-rust-client.ps1 构建默认 Rust GPUI 客户端。GPUI 依赖 core、contracts、transfer、win-platform 和 win-shell；service 依赖 contracts 而非 GPUI。core 编排设置与传输，transfer 提供共享逻辑，engine 是多入口程序。ui/ 是 Tauri 前端，但 GPUI 的 live.rs 和 commands.rs 也复用 nekodrop-desktop/src/desktop 中的代码。
app/ 下的旧 C# 不是默认安装包的运行时。build.yml 的 pr-dotnet-parity 仍比较 C# 与 Rust 的 --dump-radio-launches；Rust 读取 app/client/Locales，scripts/build-installer.ps1 编译 app/shellext。
