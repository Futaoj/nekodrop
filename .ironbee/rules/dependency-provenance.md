---
kind: check
paths:
- '**/Cargo.toml'
- '**/Cargo.lock'
- '**/package*.json'
- '**/*.csproj'
- scripts/fetch-deps.ps1
- scripts/build*.ps1
- '**/CMakeLists.txt'
- '**/third_party/**'
- LICENSE
- docs/CREDITS*.md
- .github/workflows/**
- '**/build.rs'
- scripts/*-wheels.txt
- scripts/patches/**
- scripts/toolchain.ps1
- rust/crates/nekodrop-core/src/firmware.rs
categories:
- correctness
- security
---
对新增直接依赖、构建脚本、外部源码或二进制检查必要性、来源、版本固定、锁文件、特性、目标平台与实际分发边界。核对 SPDX、署名与许可证文件、GPL-2.0-only 主工作区及独立组件之间的边界。指出缺少依据的链接或再分发变化，不自行作法律定论。依赖升级中只报告与实际变更相关的回归或可核查的供应链风险。
工作流变更需核对触发来源、执行的代码与 token 权限，不能让不受信任的 PR 接触发布凭据。
