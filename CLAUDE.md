# Notes for Claude

## 先自己想办法，再找人 / Find your own way before asking the user

教训（2026-12-12，发 v3.0.0-alpha 和 v3.0.1）：会话推 tag 被拒（403）后，我连着好几次让维护者手动推 tag、删 tag、重打 tag。其实合并 PR 一直能成功，完全可以让 GitHub Actions 去打 tag，而我直到维护者说「自己想办法」才去找这条路。

- 一步被拒时，先列出自己还能走的路（合并 PR、让工作流代劳、换一个有权限的接口），一条一条试过，实在走不通才找人。
- 不要把「请你来执行这条命令」当成默认步骤。每让维护者动一次手，都要先想清楚：这一步我真的做不了吗？
- 真要找人时，一次说清剩下的全部步骤，不要让人来回跑。

## 云端验证，禁止在维护者本机编译 Rust / Cloud Verification Only (No Local Rust Builds)

- **不要在本地运行 `cargo build` / `cargo test` / `cargo check`**（本地 `rust/target` 动辄占用 12+ GB 硬盘并高负载读写 SSD）。
- 所有编译、单测、自检、版本一致性校验全部走 **GitHub Actions 云端工作流**：
  - 推分支开 PR：自动触发 `build.yml`（全量 `rust-and-sdk` + `rtw89` + `rtl-usb`，已启用 `Swatinem/rust-cache`）、`verify.yml`（版本与 CHANGELOG 校验）与 `report-test.yml`。
  - 任意分支按需验证：直接运行 `gh workflow run verify.yml --ref <branch>`（支持 `-f crates="nekodrop-mtav1 nekodrop-localsend"` 快速定向单测，不填则跑全量 workspace + engine/service/CLI selftest）；如需在合并前验证完整安装包构建，可触发 `gh workflow run build.yml --ref <branch>`。
  - 推 `main` 后 `verify.yml` 会自动跑带缓存的 Rust workspace 测试与自检。

## 发版 / Releasing

- 合进 main 就会发版（`.github/workflows/release.yml`）：`installer/nekodrop.iss` 里的 `AppVersion` 还没有对应的 tag，并且 `CHANGELOG.md` 里有 `## v<版本> (...)` 这一节时，工作流会先做 10 秒版本一致性快检，再自动构建、打 tag、发布。不需要任何人推 tag。
- 发版步骤：同步更新以下 6 处版本号并写 `CHANGELOG.md` 条目，直接走云端 CI 验证与发布：
  - `installer/nekodrop.iss`（`#define AppVersion`）
  - `rust/crates/nekodrop-core/src/platform_hooks.rs`（`APP_VERSION`）
  - `rust/crates/nekodrop-cli/src/lib.rs`（`cmd_selftest` 里的 `APP_VERSION` 断言）
  - `rust/crates/nekodrop-desktop/tauri.conf.json`（`version`）
  - `rust/crates/nekodrop-mcp/Cargo.toml` 与 `rust/Cargo.lock`（`nekodrop-mcp` 版本）
- 版本类型由 CHANGELOG 小标题括号里的文字决定：`Stable` 发正式版；`Alpha`、`Beta` 发测试版，应用内更新不推送；其他写法发 `Preview` 预览版，预览用户会收到更新。带 `-alpha` 这类后缀的版本号，更新器一律不推送。
- 发布后只保留最新 5 个非稳定版 release；稳定版和所有 tag 都保留。
