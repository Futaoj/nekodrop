---
paths:
- CHANGELOG.md
- installer/nekodrop.iss
- rust/crates/nekodrop-core/src/platform_hooks.rs
- rust/crates/nekodrop-cli/src/lib.rs
- rust/crates/nekodrop-desktop/tauri.conf.json
- rust/crates/nekodrop-mcp/Cargo.toml
- rust/crates/nekodrop-core/src/updater.rs
- rust/crates/nekodrop-desktop/src/desktop/launch_update.rs
- .github/workflows/build.yml
- .github/workflows/verify.yml
- .github/workflows/release.yml
- .github/workflows/gitee-sync.yml
- scripts/build-installer.ps1
- scripts/build-rust-client.ps1
- scripts/export-gitee.py
- CLAUDE.md
categories:
- correctness
- editorial
---
CLAUDE.md 指定 Rust 编译、测试与版本核验走 GitHub Actions，不在维护者本机运行 cargo build/check/test。build.yml 的 PR、可复用发布与手动构建作业不同。verify.yml 可按 crates 定向。release.yml 检查 main 上 AppVersion、变更日志、标签和已有 release，另有 tag 路径。CHANGELOG 标题影响 Stable 与预发布分类。安装器打包脚本拒绝旧 Python 运行时，但 CI 自检脚本本身可以使用 Python。
