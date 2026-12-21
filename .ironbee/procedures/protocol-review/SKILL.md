---
name: protocol-review
description: 发现、协议路由、握手、收发、序列化、重试、归档解包或跨端行为发生变化时使用。
---
## 触发条件
发现、协议路由、握手、收发、序列化、重试、归档解包或跨端行为发生变化时使用。只跟踪受影响的层；无线电内部优化不自动意味着上层文件格式变化。

## 重点文件
docs/rust-transport-rpc.md、rust/crates/nekodrop-core/src/transport.rs、nekodrop-airdrop/src/{beacon,mdns,sender,receiver,extract}.rs、nekodrop-mtav1/src/{bluetooth,wifi_sta,transfer}.rs、对应协议 crate 与 scripts/test-rust-transports.py。

## 检查步骤
1. 在受影响的方向追踪最短事件链，注明实际协议、发现与数据通道、请求 ID、接受、取消、完成及丢失事件。对照 core/src/protocols.rs 的 spec_for_peer、spec_for_request 和未命中时的 AirDrop 分支。检查前缀冲突、停用协议和错投回复；不要将 v1 的接收问题套到 v2 的发送路径。
2. 用旧发送端/新接收端及相反方向检查可选字段、长度、大小写、端口和超时；涉及 AirDrop 时区分 BLE 唤醒、AWDL、looking.rs 的 /Discover 与 /Ask 前重试和实际上传；核对关闭发现和联系人模式不被回退路径绕过。
3. 对重复事件、半途断线、拒收与文件解压检查状态只结束一次。确认同名不同目录保留、接收根目录不越界、临时网络/文件按所有结果清理。
4. 触及时隙或调度时对照 radiocommon/include/awdl_schedule.h 的 16 项序列、边界与 guard 时间，核对时钟单位、回绕及无 peer 时的回退。查看 scripts/awdl/peer_aging_test.c、slave_frame_test.c 对应分支，不把 AWDL 同步等同于 AirDrop 接收成功。

## 风险判断
未同意便接收、文件写错、持久改变网络设置或旧对端完全断联是显著回归。硬件发现不稳只列待验证条件。

## 建议测试
按需查 lazy_lifecycle_cached_state_and_routing 和对应 crate 测试；选受影响协议的 loopback/interop 脚本。覆盖空文件、嵌套目录、非 ASCII、断线、用户拒绝。真实手机与 PC 两端分别注明协议、系统和方向，不能用 loopback 代替。
