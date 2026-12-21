---
name: ui-review
description: GPUI 主窗口、主题、托盘、设置、通知、插件页面、语言资源或 Tauri UI 变化时使用。
---
## 触发条件
GPUI 主窗口、主题、托盘、设置、通知、插件页面、语言资源或 Tauri UI 变化时使用。

## 重点文件
rust/crates/nekodrop-gpui/src/{main,navigation,apps,live,plugin_views,skin}.rs、nekodrop-core/src/l10n*.rs、app/client/Locales/、ui/src/types/ipc.ts、ui/src/lib/tauri.ts、.agents/skills/create-theme/SKILL.md。

## 检查步骤
1. 从 GPUI 的 live.rs、commands.rs 反查 #[path] 和 include!；不能只凭 nekodrop-desktop 路径认定仅影响 Tauri。沿用户真正点击的控件→命令→异步响应→页面状态核对。检查权限拒绝、忙碌、离线和失败时的呈现，不把演示数据当成后端成功。
2. 若涉及导航，区分内置项与插件、短按与拖动；检查首帧前松手、提前移动、拖出窗口、重复点击、失焦、重启持久化和已移除入口。一个操作不应重复派发。
3. 核对语言键、占位符、回退和实际载入的资源；检查长译文、高 DPI、窗口缩放、明暗与高对比。通知预览不得无意展示敏感内容。
4. 语言改动从 nekodrop-core/src/l10n.rs 的 self_test 和 l10n_self_test_and_formatting 追踪九种语言、占位符与 app/client/Locales/en.json 源一致性。区分英文源过期、正常回退和真正不可达的 UI。

## 风险判断
误操作、意外唤醒无线电、功能不可达、持久状态错位或隐私泄露优先；不凭审美要求重做。

## 建议测试
建议 pr-desktop-snapshots 和受影响控件的交互测试，静态截图不证明事件生效。侧栏按 navigation.rs 的 HOLD_MS 检查阈值前后、长按前超出移动容差后再停住、已激活后拖动；对照 long_press_does_not_arm_a_swipe、drag_preserves_identity_and_order，重启后比较稳定 ID。
