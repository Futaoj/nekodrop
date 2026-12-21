---
name: rust-core-review
description: Rust 核心、进程监管、异步取消、FFI、公共类型、持久化或依赖发生变化时使用。
---
## 触发条件
Rust 核心、进程监管、异步取消、FFI、公共类型、持久化或依赖发生变化时使用。

## 重点文件
rust/Cargo.toml、rust/Cargo.lock、rust/crates/nekodrop-{core,contracts,transfer,engine,service}/、service/src/{supervisor,supervisor_watchdog,supervisor_mock}.rs。

## 检查步骤
1. 从入口查到真实消费者，列出新增依赖方向、feature 与平台条件。核对同名二进制或 applet 分派，避免仅改旧实现。检查默认值和旧配置读写、未知字段保留。
2. 逐个 await、线程回调和锁边界追踪持有对象；找出可实现的死锁顺序、发送端堵塞或旧 generation 回写新会话的路径。检查队列满、对端关闭和重启。
3. 核对 unsafe 前提、长度和所有权、Win32 返回值。按成功、错误、取消、panic 检查析构、临时文件及句柄，核对 service/src/card.rs 的 catch_unwind 对 rust/Cargo.toml 中 release panic 策略的依赖；不能把 panic 当作可跨 FFI 的错误返回。
4. 服务变更按 supervisor_mock.rs 选择最接近的证据：retry_and_cancel、sleep_and_wake、clean_handback_code10_restarts_device 或 control_contract。沿 supervisor_handback.rs 追踪 epoch 改变时旧任务能否影响新会话；mock 不证明实际驱动已恢复。
5. 涉及客户端连接时，对照 core/src/service_link.rs 的 connect_default 与 observe_default。追踪断线释放、重连时重新发送 hold-radio 与退出时序，检查 supervisor.rs 的 on_client_disconnect 如何释放持有状态。对应回归用例在 supervisor_mock.rs：hold_radio_blocks_ondemand_wake_until_released_or_disconnected。

## 风险判断
需要具体并发交错或输入才报告；区分测试 unwrap 和生产可触发崩溃。数据丢失、资源无上界、服务不可恢复优先。

## 建议测试
建议 Actions verify.yml 的 crates 定向测试，再查涉及的 workspace 与 release selftest；用 mock 模拟慢读、队列满、断线及重连，不在维护者本机编译。
