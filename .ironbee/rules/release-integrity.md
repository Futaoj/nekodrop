---
kind: check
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
categories:
- correctness
- security
---
仅检查本次涉及的发布、打包或更新路径。发版时核对六处版本（含 rust/Cargo.lock 的 nekodrop-mcp 条目）、CHANGELOG 标题、渠道、目标提交与安装包。更新器变更核对候选版本、来源和安装前摘要校验，不能因镜像或回退降低验证要求。工作流不得以放宽权限、删除验证或向不受信任的 PR 暴露凭据来通过检查。仅改依赖或普通功能不要求改版本或补发布记录。
