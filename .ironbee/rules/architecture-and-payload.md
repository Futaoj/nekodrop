---
kind: check
paths:
- rust/**
- ui/src/**
- sdk/**
- plugins/**
- installer/**
- app/shellext/**
- scripts/build*.ps1
- scripts/stage-*.ps1
- scripts/prepare-appleid-plus.py
- scripts/patch-appleid.py
- scripts/pack-plugin.ps1
- '*/radio.json'
- radiocommon/include/radio_*.h
- .github/workflows/build.yml
- .github/workflows/release.yml
categories:
- correctness
---
按实际发布路径检查 UI、传输、服务、radio 与插件隔离。报告会使普通客户端依赖管理员权限、服务依赖桌面会话、受限插件绕开宿主或协议互相拖垮的耦合。默认核心与安装包不得重新依赖 Python 运行时；区分构建/测试脚本、独立 SDK 示例与实际打包文件。检查 scripts/build-installer.ps1 的 payload 门禁。无关大规模重构只有在混入行为变化、破坏兼容或遮蔽关键修复时才提出拆分建议。
