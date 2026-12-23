# iPhone 短信验证码自动抓取（ANCS OTP）

独立的 Nekodrop API 3 插件（`.nekoplugin`），包 ID `io.nekodrop.ancs-otp`。它通过 Apple ANCS（Apple Notification Center Service）读取已绑定 iPhone 的新短信通知，提取验证码，自动复制并发布 Neko Island 验证码胶囊，同时提供托盘菜单与原生侧栏管理页。

- 入口：`nekodrop-ancs-otp.exe`（JSON Lines / UTF-8 over stdin/stdout）
- 版本：`0.1.0`，最低 Nekodrop `3.6.0`
- 工程：`plugins/ancs-otp/`，独立的 Cargo 工程，不加入主 `rust/` workspace，也不改主程序源码

## 功能概览

- 读取 iPhone Notification Source，过滤改通知、移除通知以及 `PreExisting` 历史积压。
- 串行查询 ANCS Control Point，每次只查一个 UID，5 秒超时；Data Source 分片按 BLE MTU 增量重组。
- 中英文高精度 OTP 提取：6 位纯数字优先、4–8 位数字、`123-456 / 123 456`、`G-123456`、强语境 6 位混合码；排除快递取件码、金额、日期、尾号、订单号、热线、URL 等误报语境。
- 60 秒纯内存 `(code, sender)` 去重；验证码过期、关闭或暂停后从活跃内存状态清除。
- 验证码胶囊、固定 Action ID、三托盘菜单项、`nekopage/1` 原生侧栏页以及「模拟收到测试验证码」。
- ANCS 独立授权：`config.ancsGranted` 为 `false` 时不发起任何蓝牙调用，只用警告 bar 与侧栏页提示授权路径。
- 蓝牙/GATT 连接断开与扫描停止均指数退避重连（2 → 5 → 10 → 30 秒），不会快速刷日志。
- 剪贴板、通知、UI bar/menu/page 权限动态关闭时降级继续运行，不崩溃。

## 权限与隐私红线

Manifest 申请的权限严格为：

```json
["bluetooth", "ancs", "clipboard", "notify", "ui-bar", "ui-menu"]
```

- **不申请** `lan`、`internet`、`send-files`、`receive-files`，`firewall` 为 `[]`。即使网络不可用且 `--address` 为空，声明了 `bluetooth` 也能正常拉起。
- 原始 `title / subtitle / message`、发送方、验证码与剪贴板内容都不落盘；只有 `state.json` 中的 `deviceAddress` 与 `deviceAlias` 会被持久化。
- 日志不包含短信正文、字段标题或验证码数字，只记录操作与长度，例如 `ancs: connected`、`ancs: otp matched (len=6)`。
- 有效验证码仅在内存中保留 `displaySeconds` 秒；过期、点击关闭、暂停或退出都会清除活跃码状态。
- `maskInNotify` 只影响本插件发送的 `notify` 通知正文。宿主在 `clipboard` 调用后的系统提示由宿主控制，仍可能展示剪贴板内容（见 `docs/PLUGINS.md`）；插件无法隐藏该提示。
- `--data/state.json` 只有下面两个字段，且仅在首次绑定写入或成功连接后更新：

```json
{"deviceAddress":"AA:BB:CC:DD:EE:FF","deviceAlias":"iPhone"}
```

## 安装与 iPhone 开启步骤

1. 构建或下载 `io.nekodrop.ancs-otp-0.1.0.nekoplugin`，在 Nekodrop 的插件/商店界面从文件安装并启用。
2. 打开 **设置 → 商店 → 已安装插件**，进入本插件并开启 **「读取 iPhone 通知（ANCS）」** 授权，同时确认蓝牙、剪贴板、通知、状态栏/菜单权限开启。授权变更会让宿主重启插件。
3. 打开 Windows 和 iPhone 的蓝牙；保持 iPhone 靠近电脑、屏幕点亮。
4. 完成首次设备绑定，二选一：
   - 在插件侧栏页的「附近的 Apple BLE 设备」中选择 iPhone，点「连接」。
   - 用 iPhone 上的 LightBlue 等 BLE 工具连接这台电脑，找到服务 `6e6b6472-616e-6373-6f74-7062696e6401`，向特征 `6e6b6472-616e-6373-6f74-7062696e6402` 写入任意字节。主机收到 `gatt_written` 后会把写入方蓝牙地址发送给插件，插件立即保存并尝试 ANCS 连接。
5. 在 iPhone 的 **设置 → 蓝牙 → 本机设备旁 ⓘ** 中打开 **「共享系统通知」**（Share System Notifications），并允许通知预览。若 Windows 弹出配对请求，请按系统提示完成配对。
6. 用另一台手机给 iPhone 发一条验证码短信。成功后状态栏会出现 `验证码 492013 · 已复制 · 【招商银行】` 胶囊（替换成实际验证码/签名），可按设置发送 Windows 通知。
7. 没有真机时可点侧栏页底部的 **「模拟收到测试验证码」**；它只在内存中触发一次 `123456` 流程，不访问蓝牙、不写文件，可用来联调 Neko Island 与通知。

> ANCS 依赖 Windows 适配器的 BLE 外设/中心角色和 iPhone 的「共享系统通知」。如果适配器不支持外设角色，首次绑定只能用扫描或手动地址；如果 iPhone 不提供 ANCS 服务或系统蓝牙关闭，插件会按退避策略重试并在侧栏页显示状态。

## 设置

| key | 默认 | 说明 |
|---|---|---|
| `autoCopy` | `true` | 自动写入剪贴板；关闭后仍可在胶囊里点「复制验证码」 |
| `notifyOnOtp` | `true` | 发送 Windows 通知；可单独关闭而保留状态栏/灵动岛胶囊 |
| `maskInNotify` | `false` | 仅隐藏本插件 `notify` 正文中的数字，改为「验证码已复制到剪贴板」；宿主自带的剪贴板写入提示不受控制 |
| `smsOnly` | `true` | 只接受 `com.apple.MobileSMS`（iMessage 也使用该 Bundle ID）；关闭后其他 App 必须命中强语境关键词，且拒绝 `code is` / `code:` 这类弱提示 |
| `displaySeconds` | `45` | 10–180 秒；到期后清除活跃验证码并隐藏/恢复 bar |
| `deviceAddress` | `""` | 可选 `AA:BB:CC:DD:EE:FF`；优先于已记住地址，留空自动记住最近成功绑定的 iPhone |

> `smsOnly` 是 ANCS 的 App 级过滤：iPhone 的 SMS 与 iMessage 都使用 `com.apple.MobileSMS`，ANCS 不提供二者类型区分，因此开启时也会处理该 App 的 iMessage 验证码。
>
> 自定义 GATT 写入绑定按需求保持「写入任意数据即可记住地址」，没有应用层口令或配对确认；附近能连接该服务的 BLE 设备可以覆盖记忆地址。请在可信环境使用首次写入绑定；需要固定设备时优先在设置中填写 `deviceAddress` 或使用扫描列表连接。

## UI 前向联动契约

命中后条状胶囊（`set_bar`）：

- `visible: true`，`tone: "ok"`
- 自动复制成功：`验证码 <code> · 已复制 · <sender>`
- 未自动复制：`验证码 <code> · <sender>`
- 文本按 80 字符安全截断，优先保留完整 `code`
- 固定动作：`copy_otp`（复制验证码，primary）与 `dismiss_otp`（关闭）

通知（`notify`）标题 `iPhone 验证码 · <sender>`（≤64 字符）；正文不遮罩时 `<code>（已自动复制到剪贴板）`，遮罩时纯文本 `验证码已复制到剪贴板`。本地与宿主都遵守 3 秒通知限流。

托盘菜单 `set_menu.tray` 固定三项：

1. `copy_last`：复制最近验证码；没有未过期活跃码时 `enabled: false`
2. `reconnect`：重新连接 iPhone
3. `toggle_pause`：暂停/恢复自动抓取，带 `checked` 状态

侧栏页 `nekopage/1`（route `ancs-otp`）包含：ANCS 授权状态与蓝牙/ANCS 连接状态、分步引导、附近 Apple BLE 设备（点击连接）、已记住设备解绑、测试验证码按钮。

## 协议实现要点

- **ANCS UUID**：Primary `7905f431-b5ce-4e99-a40f-4b1e122d00d0`；NS `9fbf120d-6301-42d9-8c58-25e699a21dbd`；CP `69d1d8f3-45e1-49a8-9821-9bbdfdaad9d9`；DS `22eac6e9-24d6-4bb5-be44-b36ace7c7bfb`。
- `gatt_connect` **显式传 `service`** 为 ANCS Primary UUID；否则宿主的 ANCS 过滤不会返回服务。
- 订阅顺序：**先 Data Source，再 Notification Source**，避免第一条通知的 DS 回包在订阅前丢失。
- Notification Source 为 8 字节小端帧：仅 `EventID == 0` 且 `(EventFlags & 0x04) == 0` 才入队。
- `GetNotificationAttributes` 请求 15 字节：`00 + uid_le + 00 + 01 80 00 + 02 80 00 + 03 00 02`。
- Data Source 支持逐字节/20 字节 MTU 分片；UTF-8 非法字节使用 `from_utf8_lossy`，超长/重复/未知属性/尾随数据/timeout 残包安全丢弃并重置。
- `ble_scan` 使用 `active: true`；自定义可写 GATT 服务不使用 `ble_advertise`，更不会使用 Apple 公司 ID `76`。
- `ble_stopped` 与 `gatt_closed` 均走 2→5→10→30 秒退避，连接稳定 30 秒后才重置连接退避；`quit` 时关闭连接、GATT server 与扫描。
- 记住的地址没有 `addressType` 时，连续连接尝试依次使用 `random`、`public`、省略并交由 Windows 判断；不会把类型额外写入 `state.json`。
- 剪贴板/通知调用失败（含 `permission: ...`）时继续运行；应用不会依赖网络或 LAN 地址。

实现分为纯 Rust 模块：

- `src/ancs.rs`：UUID、NS 解析、CP 编码、DS 增量重组。
- `src/otp.rs`：中英文 OTP 提取、打分、反例排除、60 秒去重、胶囊文本格式化。
- `src/ui.rs`：bar/menu/page 载荷纯构造与 host schema 自测。
- `src/bridge.rs`：NPP-User v3 JSON Lines、序号 RPC、reply 路由。
- `src/main.rs`：线程模型、BLE 状态机、连接/重试、动作处理、状态持久化。

## 构建、测试与打包（仅云端）

本仓库禁止在维护者本机对 Rust 工程运行 `cargo build / cargo test / cargo check`。使用独立 GitHub Actions 工作流 `.github/workflows/ancs-otp.yml` 云端验证：

- 触发：修改 `plugins/ancs-otp/**` 或手动 `gh workflow run ancs-otp.yml --ref <branch>`。
- 步骤：`cargo test --locked` → `plugin.json` 校验 → release 编译 → 用真实 exe 跑 fake-host 协议 smoke → 复制成洁净目录 → `scripts/pack-plugin.ps1` 打包 → 校验 zip 条目与 SHA-256 → 上传 artifact。
- Artifact：`ancs-otp-plugin`，内含 `io.nekodrop.ancs-otp-0.1.0.nekoplugin` 与 `.sha256`。

普通开发者若要在自己的机器手动打包，可参考（维护者本机请勿运行）：

```powershell
cargo test --manifest-path plugins/ancs-otp/Cargo.toml --locked
cargo build --manifest-path plugins/ancs-otp/Cargo.toml --release --locked
$stage = Join-Path $env:TEMP 'ancs-otp-package'
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item plugins/ancs-otp/plugin.json $stage
Copy-Item plugins/ancs-otp/target/release/nekodrop-ancs-otp.exe $stage
Copy-Item plugins/ancs-otp/README.md $stage
pwsh -File scripts/pack-plugin.ps1 $stage -Out build/plugins
```

注意不要把含 `target/`、`src/`、`Cargo.toml` 的源码目录直接传给 `pack-plugin.ps1`；先复制到只包含 `plugin.json`、exe 与 README 的洁净暂存目录。

## 测试覆盖

- `ancs.rs`：UUID 常量、NS 8 字节解析、`PreExisting` 过滤、Modified/Removed 忽略、CP 15 字节编码、单包/多包/逐字节 DS 重组、NUL 裁剪、非法 UTF-8、UID 不匹配、未知/重复/超长字段、超长缓冲、超时残包。
- `otp.rs`：国内银行/支付宝/微信/运营商/电商短信、Apple ID / Google / GitHub / AWS / Discord 英文短信、`123-456` / `123 456` / `G-123456` / 混合字母数字码、多数字干扰与反例（取件码、消费通知、订单号、日期、金额、手机尾号、热线、URL、百分比、有效期、弱关键词）。
- `otp.rs` 去重：同 `(code, sender)` 60 秒内抑制、60 秒边界释放、不同 sender/code 独立。
- `ui.rs`：bar 80 字符约束与固定 Action、菜单三项状态、`nekopage/1` 控件 ID 唯一性/字段长度/页脚/设备上限。
- `main.rs`：MAC 消毒、十六进制编解码、设置默认与范围、通知标题/正文隐私、状态文件字段白名单、特征值大小写无关查找。
- `scripts/smoke_host.py`：启动真实 release exe，使用 JSON Lines fake host 验证 `ancsGranted=false` 时零 BLE 调用、警告 UI、测试验证码；验证 `gatt_written` 绑定后显式 ANCS service 连接、DS→NS 订阅顺序、CP 15 字节请求、分片 DS 重组、剪贴板/通知/胶囊/菜单、`PreExisting` 过滤、暂停恢复、日志隐私与 `state.json` 字段白名单。
- 清单校验：`scripts/validate_manifest.py` 对照 contracts 与 pack 脚本检查 API、ID、版本、权限、入口、设置默认值/范围/`maxLength`。

## 排障

- 侧栏页提示没有 ANCS 授权：按页面路径打开 **设置 → 商店 → 已安装插件 → 读取 iPhone 通知（ANCS）**；关闭状态不会扫描或连接蓝牙。
- 有授权但找不到设备：确认 Windows 蓝牙开启；iPhone 保持屏幕点亮并靠近电脑；点击「开始扫描」。部分 iPhone 只在特定广播中带 Apple 厂商 ID，可用 LightBlue 写入路径完成首次绑定。
- 已绑定但无法连接：iPhone 随机 BLE 地址可能变化。点「重新扫描」后重新选择设备；或在设置中清空 `deviceAddress`，让插件使用最近成功地址。
- 收不到通知：确认 iPhone 蓝牙详情页开启了「共享系统通知」，以及本插件 `smsOnly` 是否过于严格；可先用页面的测试验证码验证剪贴板/通知/Neko Island 链路。
- 状态栏没有「已复制」：说明写入剪贴板失败或关闭了 `autoCopy`；检查剪贴板权限，或点击胶囊里的「复制验证码」。
