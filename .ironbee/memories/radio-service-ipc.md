---
paths:
- rust/crates/nekodrop-service/**
- rust/crates/nekodrop-contracts/src/service_protocol.rs
- rust/crates/nekodrop-contracts/src/pipe_trust.rs
- rust/crates/nekodrop-contracts/src/station_tap.rs
- rust/crates/nekodrop-core/src/service_link.rs
- rust/crates/nekodrop-core/src/runtime.rs
- rust/crates/nekodrop-flclash-link/src/station_monitor.rs
- rust/crates/nekodrop-gpui/src/live/experiments.rs
- rust/crates/nekodrop-gpui/src/radio.rs
- rust/crates/nekodrop-gpui/src/wireless.rs
- rust/crates/nekodrop-desktop/src/desktop/radio.rs
- installer/install.ps1
- installer/report.ps1
- installer/restore.ps1
categories:
- correctness
- editorial
---
contracts/src/service_protocol.rs 定义 NekoDropService 的 \\.\pipe\nekodrop。service/src/control_pipe.rs 异步传输 JSON，显式 DACL 限制网络登录，慢客户端有独立有界发送队列。contracts/src/pipe_trust.rs 检查服务端所有者。supervisor.rs 分派命令；supervisor_launch、watchdog、handback 处理启动、重试与交还。On-Demand 和 Concurrent 不共享所有前提。radio 的 generation 用于区分旧进程输出；服务在线不能证明 UI 或协议进程健康（#626）。
