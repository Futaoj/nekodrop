---
from: .ironbee/procedures/release-review/SKILL.md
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
---
