---
name: platform-review
description: 变更 Windows 最低版本、平台 API、架构、可选依赖、系统集成或对端兼容时使用。
---
## 触发条件
变更 Windows 最低版本、平台 API、架构、可选依赖、系统集成或对端兼容时使用。

## 重点文件
installer/nekodrop.iss、rust/Cargo.toml、各 crate 的 Cargo.toml、nekodrop-win-platform/、nekodrop-win-shell/、scripts/build-rust-client.ps1、docs/COMPATIBILITY.md、README.md。

## 检查步骤
1. 分别列出宿主 OS/CPU、驱动架构、可选模块和协议对端。比较 installer 允许范围、CI 编译目标、导入符号和实际调用；x64compatible 不等于原生 ARM 驱动。
2. 对旧系统缺失 API、可选组件未安装、非管理员用户与不同 Windows 路径/语言检查加载顺序、条件编译和能力回退。仅降低版本门槛不能证明兼容。
3. 若对端格式变化，核对未知字段、字符编码、保留文件名和系统差异；区分稳定支持、实验和计划中功能。

## 风险判断
默认安装或启动即失败、错误声明支持、无法交还驱动是高风险。没有要求增加新平台时，不以 Linux/macOS 客户端缺失为缺陷。

## 建议测试
建议最低声明 Windows build 和当前 Windows 11 的安装、首启、托盘、传输、恢复矩阵；对端按协议挑受影响版本。云端构建和平台实测分开记录。
