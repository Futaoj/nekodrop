---
name: release-review
description: 改版本号、CHANGELOG 发布段、打包、发布工作流、分发或升级逻辑时使用。
---
## 触发条件
仅执行本次差异涉及的步骤。单独改依赖、翻译、功能或非发布日志，不据此要求发版。版本核验要读取锁文件，但不能仅因锁文件变化要求新版本。

## 重点文件
CLAUDE.md、.github/workflows/{verify,build,release,report-test,gitee-sync}.yml、installer/nekodrop.iss、CHANGELOG.md、scripts/build-installer.ps1、scripts/export-gitee.py、nekodrop-core/src/updater.rs、nekodrop-desktop/src/desktop/launch_update.rs。

## 检查步骤
1. 改版本或发布流程时，以 AppVersion 为基准，比对 core/src/platform_hooks.rs、cli/src/lib.rs 自检、desktop/tauri.conf.json、mcp/Cargo.toml 与 rust/Cargo.lock 的 nekodrop-mcp 包。核对 CHANGELOG 标题能被发布脚本读取且渠道符合意图。
2. 对照 PR、main、tag、workflow_call 和手动触发的 paths、if、needs、权限及 artifact 名称；检查跳过的作业不能被当成通过，来自 fork 的代码不能接触发布凭据。
3. 核对版本未重复发布，构建、签名状态和发布对象相同，预发布不替代 Latest。检查安装器 payload 以及镜像导出约束；镜像失败和 GitHub 发布失败分别说明。
4. 沿 scripts/build-installer.ps1 对照暂存目录和最终分发物：区分中间 CLI 与最终 nekodrop-engine.exe cli verify-manifests，核实重命名或 shim 后实际执行的二进制，而非只查源文件同名。
5. 更新器变更分别跟踪 GitHub API 与 Atom/HTML 回退，核对草稿、prerelease、数字版本、安装包来源和摘要，检查校验失败不会进入 launch_update。区分 release.yml 按标题命名和客户端按版本、渠道筛选。

## 风险判断
误触发正式发布、发布错误提交、升级降级、丢失必需二进制或权限扩大优先。审查本身不能运行发布或更改分支保护。

## 建议测试
按改动选择云端 version-and-changelog、installer 或 updater.rs 的 parse_releases_filters_channel_and_requires_digest 等测试。对既有产物核验 tag SHA、Release 属性和摘要；不推测试 tag。
