---
name: windows-installer-review
description: 安装、更新、卸载、服务权限、注册表、设备驱动或恢复工具变化时使用。
---
## 触发条件
安装、更新、卸载、服务权限、注册表、设备驱动或恢复工具变化时使用。

## 重点文件
installer/nekodrop.iss、installer/{install,uninstall,restore,report,setup-tap}.ps1、scripts/build-installer.ps1、driver/、nekodrop-service/src/{control_pipe,supervisor_handback}.rs、.github/workflows/report-test.yml。

## 检查步骤
1. 对照 Inno Setup 入口、打包清单与实际脚本，标出每个管理员步骤接收的路径、参数和身份，确认未把普通用户可改内容当成高权限程序。
2. 按安装前、部分失败、成功升级、卸载后列出服务、TAP、网卡绑定、防火墙、文件和用户设置的所有者。验证多次运行及不存在项处理，不清除其他应用的资源。
3. 对照退出码和恢复路径，追踪中断后的下一次启动。检查服务停止、等待及驱动交还次序；报告脚本变更应保留脱敏测试。
4. 核对自检的工作目录和实际日志。installer/install.ps1 -SelfTest 仅在同目录有报告及恢复脚本时分别比较四张表及 Intel ID；comparison skipped 不能证明一致。另验 installer/report.ps1 -SelfTest 和脱敏 fixture，不用 report-test 单独代替安装检查。

## 风险判断
提权、非目标设备/文件被改、失去联网能力或卸载无法恢复为高影响；脚本成功不等于驱动健康。

## 建议测试
检查云端 build.yml 实际运行的 installer 步骤和 report-test.yml 的 PowerShell 5.1 fixture；另建议干净 Windows、旧版升级、失败回滚、重复卸载矩阵。涉及硬件由维护者安排实机。
