---
kind: check
paths:
- rust/crates/nekodrop-service/**
- rust/crates/nekodrop-contracts/src/service_protocol.rs
- rust/crates/nekodrop-contracts/src/pipe_trust.rs
- rust/crates/nekodrop-contracts/src/station_tap.rs
- rust/crates/nekodrop-core/src/service_link.rs
- rust/crates/nekodrop-core/src/runtime.rs
- rust/crates/nekodrop-flclash-link/src/station_monitor.rs
- rust/crates/nekodrop-gpui/src/live/experiments.rs
- rust/crates/nekodrop-core/src/plugin_installer.rs
- rust/crates/nekodrop-core/src/store.rs
- rust/crates/nekodrop-win-platform/src/uac.rs
- rust/crates/nekodrop-win-platform/src/firewall.rs
- rust/crates/nekodrop-win-platform/src/hooks.rs
- rust/crates/nekodrop-win-shell/src/shell_reg.rs
- rust/crates/nekodrop-desktop/src/desktop/launch_update.rs
- app/shellext/**
- driver/**
- installer/**
- scripts/build-installer.ps1
- scripts/build-rust-client.ps1
- scripts/driver-settings.ps1
- scripts/package-driver.ps1
- scripts/take-card.ps1
- scripts/give-card.ps1
- rtw89radio/scripts/**
categories:
- correctness
- security
---
核对 named pipe 两端身份、DACL、命令授权、长度和路径。对照 control_pipe、service_protocol 和 ServiceLink，检查只读观察、重连、退出和客户端断开对 hold-radio 所有者的影响，不让过期会话恢复已取消的操作。
对涉及的安装、升级、接管、失败回滚、休眠或卸载路径，检查管理员操作是否作用于预期服务、可执行文件和设备。区分已绑定设备与目录回退；不能只因 ID 已知就改动另一张卡。验证交还原驱动、TAP、防火墙、开机项和用户数据的清理边界。恢复失败必须可见、可重试，不能提前标记成功。
