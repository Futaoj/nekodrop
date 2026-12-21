---
name: plugin-sdk-review
description: manifest、商店、模块安装与更新、沙箱、宿主权限、插件动作、NPP 或 SDK 变化时使用。
---
## 触发条件
manifest、商店、模块安装与更新、沙箱、宿主权限、插件动作、NPP 或 SDK 变化时使用。

## 重点文件
docs/PLUGINS.md、sdk/protocol/npp-user-v3.schema.json、sdk/protocol/npp-radio-v1.schema.json、sdk/plugin-dotnet/、sdk/plugin-python/、nekodrop-contracts/src/plugin_manifest.rs、nekodrop-core/src/{plugin_host,plugin_installer,store}.rs、nekodrop-win-platform/src/sandbox.rs、nekodrop-service/src/radio_plugin_host.rs。

## 检查步骤
1. 确定普通模块或 radio 模块，核对 api、ID、版本、最低客户端要求及消息类型。普通插件对照 Rust、.NET、Python 实际消费路径；radio.json 则对照 radio_manifest.rs 的 entry/hardware 和历史 exe/adapters 两种布局。保留旧版默认值及拒绝未知动作的行为。
2. 从索引来源、签名、包摘要、解包路径到启动进程逐段检查；对新增动作列出声明权限、实际用户授权和动作执行前校验，验证撤权及升级。涉及 ANCS 时沿 nekodrop-desktop/src/desktop/store_shared.rs 的授权记录、plugin_manifest.rs 的 ancs_authorized、nekodrop-plugin-host/src/main.rs 追到 nekodrop-win-platform/src/ble/plugin.rs 的 allow_ancs 检查。分别检查无授权、旧版本、撤权、仅 Bluetooth 和有效授权；授权不证明 iPhone 已配对。
3. 确认宿主崩溃、停用和卸载后句柄、临时授权、文件、页面、通知订阅均有归属；不能为了单个插件停无关的服务。
4. 修改 radio 事件时，核对 service/src/control_parser.rs 的 NPP-Radio JSON-Lines 和旧文本两条路径；用 parses_npp_radio_v1_json_events 和 parses_legacy_plain_text_lines 分别验证，不混用普通插件的 API 版本。
5. GPUI 的 live.rs 会载入 nekodrop-desktop 下的 plugins_shared.rs 和 store_shared.rs。涉及 UI 动作时核对 nekodrop-gpui/src/live/plugin_tests.rs 的 bar_menu_dialog_rpc 与实际宿主分派；fake_spec 和 Probe 能证明消息路由，不证明 AppContainer 授权或真实设备访问。

## 风险判断
跨沙箱读取、越权、未授权通知访问、旧客户端不可加载须给出具体条件。源自第三方并非缺陷本身。

## 建议测试
按需检查 ancs_requires_bluetooth_and_explicit_version_grant、宿主测试、pr-dotnet-parity 中的 .NET SDK 用例与 sdk/plugin-python/test_sdk.py；覆盖旧协议、缺授权、版本变化、损坏包、回滚、卸载重装和拒绝后重试。蓝牙和 AirDrop 共存需实机。
