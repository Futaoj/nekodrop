---
kind: check
paths:
- rust/crates/nekodrop-service/**
- rust/crates/nekodrop-win-platform/**
- rust/crates/nekodrop-win-shell/**
- rust/crates/nekodrop-contracts/**
- driver/**
- installer/**
- scripts/build-installer.ps1
- scripts/build-rust-client.ps1
categories:
- correctness
- security
---
检查 Windows named pipe 的调用方和服务端信任、DACL、输入边界、命令授权与路径引用。普通请求不能任意启动高权限程序或更改非目标服务/设备。沿正常、部分安装失败、升级、取消和卸载路径检查原驱动交还、管理员边界、TAP、防火墙、服务、开机项与用户设置，避免越权、重复删除和遗留资源。恢复失败必须能被观察和重试，不能提前标记成功。
