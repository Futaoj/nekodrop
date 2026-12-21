---
kind: check
paths:
- CHANGELOG.md
- installer/nekodrop.iss
- rust/crates/nekodrop-core/src/platform_hooks.rs
- rust/crates/nekodrop-cli/src/lib.rs
- rust/crates/nekodrop-desktop/tauri.conf.json
- rust/crates/nekodrop-mcp/Cargo.toml
- rust/Cargo.lock
- .github/workflows/**
- scripts/build-installer.ps1
categories:
- correctness
- security
---
只在变更发布意图、版本或流水线时检查：版本号和 CHANGELOG 标题与 release.yml、verify.yml 的解析一致，明确 Stable/Preview，检查目标提交、签名状态、重复标签、安装包和更新渠道。不得为让检查通过而删除现有验证、扩大 PR 工作流的写权限或把发布密钥暴露给不受信任的代码。普通业务 PR 不要求顺带发版。
