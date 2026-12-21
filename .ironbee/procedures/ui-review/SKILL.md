---
name: ui-review
description: GPUI 主窗口、主题、托盘、设置、通知、插件页面、语言资源或 Tauri UI 变化时使用。
---
## 触发条件
GPUI 主窗口、主题、托盘、设置、通知、插件页面、语言资源或 Tauri UI 变化时使用。

## 重点文件
rust/crates/nekodrop-gpui/src/{main,navigation,apps,live,plugin_views,skin}.rs、nekodrop-core/src/l10n*.rs、app/client/Locales/、ui/src/types/ipc.ts、ui/src/lib/tauri.ts、.agents/skills/create-theme/SKILL.md。

## 检查步骤
1. 确定变更对应 GPUI 还是 Tauri。沿用户真正点击的控件→命令→异步响应→页面状态核对。检查权限拒绝、忙碌、离线和失败时的呈现，不把演示数据当成后端成功。
2. 若涉及导航，区分内置项与插件、短按与拖动；检查首帧前松手、提前移动、拖出窗口、重复点击、失焦、重启持久化和已移除入口。一个操作不应重复派发。
3. 核对语言键、占位符、回退和实际载入的资源；检查长译文、高 DPI、窗口缩放、明暗与高对比。通知预览不得无意展示敏感内容。
4. 语言改动从 nekodrop-core/src/l10n.rs 的 self_test 和 l10n_self_test_and_formatting 追踪九种语言、占位符与 app/client/Locales/en.json 源一致性。区分英文源过期、正常回退和真正不可达的 UI。

## 风险判断
误操作、意外唤醒无线电、功能不可达、持久状态错位或隐私泄露优先；不凭审美要求重做。

## 建议测试
建议 pr-desktop-snapshots、对应导航测试及云端候选程序手动验证。导航基线：70 ms 提前移动不排序，650 ms 静止后拖动，快速连击后移开不留描边；比较重启前后稳定 ID。
