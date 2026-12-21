---
name: platform-review
description: Windows 宿主版本、平台 API、架构、可选依赖或系统集成发生变化时使用。
---
## 触发条件
仅在变更影响宿主支持范围、工具链、平台依赖或系统集成时执行。协议字段兼容交给 protocol-review；不因命中工作流就要求完整硬件矩阵。

## 重点文件
installer/nekodrop.iss、rust/Cargo.toml、各 crate 的 Cargo.toml、nekodrop-win-platform/、nekodrop-win-shell/、scripts/build-rust-client.ps1、docs/COMPATIBILITY.md、README.md。

## 检查步骤
1. 分别列出宿主 OS/CPU、驱动架构、可选模块和协议对端。比较 installer 允许范围、CI 编译目标、导入符号和实际调用；x64compatible 不等于原生 ARM 驱动。
2. 对旧系统缺失 API、可选组件未安装、非管理员用户与不同 Windows 路径/语言检查加载顺序、条件编译和能力回退。仅降低版本门槛不能证明兼容。
3. 对照 scripts/build-installer.ps1 的 app/shellext 和实际分发程序，检查新 API 在加载时还是调用时解析。若涉及驱动，分别核对 INF、目标架构和用户态程序，不把 runner 构建成功当成最低系统实测。

## 风险判断
默认安装或启动即失败、错误声明支持、无法交还驱动是高风险。没有要求增加新平台时，不以 Linux/macOS 客户端缺失为缺陷。

## 建议测试
建议最低声明 Windows build 和当前 Windows 11 的安装、首启、托盘、传输、恢复矩阵；对端按协议挑受影响版本。云端构建和平台实测分开记录。
