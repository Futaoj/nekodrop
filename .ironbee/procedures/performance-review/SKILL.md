---
name: performance-review
description: 吞吐、延迟、CPU、内存、帧率、队列、调度或批处理优化时使用。
---
## 触发条件
仅在改动涉及吞吐、延迟、CPU、内存、帧率、队列、调度或批处理时使用。非热点改动不要求跑分。

## 重点文件
docs/TESTING.md、radiocommon/、iwxradio/src/iwx_sta.cpp、mtkradio/src/mtk_dev.cpp、mtradio/src/radio_mt_main.cpp、对应 Rust 传输热点与 GPUI 刷新路径。

## 检查步骤
1. 确定比较基线、热点和瓶颈。从循环频率、对象大小、队列上界、重试次数或锁范围推导变化，检查是否仅将压力转移给另一个进程。
2. 核对短包和大文件、空闲和繁忙、单设备与多设备、跨信道及掉线恢复。验证控制消息不会被数据批量发送饿死；局部特性不得误开给不同芯片。
3. 改共享队列时按 include 和实例化位置确定消费者。例如 radiocommon/include/rx_ba_reorder.h 的 mtk::RxBaReorder 同时被 mtkradio、mtradio 和 rtw89radio 使用。只跟踪本次改动可达的分支，核对 peer/TID 隔离、序号回绕、重复帧、空洞超时与会话重置；不要把命名空间当成厂商边界。
4. 将吞吐与正确性对照：字节数、文件一致性、时延尾部、失败率、资源峰值、空闲功耗与并发 Wi-Fi。检查统计口径与单位。

## 风险判断
可证明的无界增长、阻塞和数据损坏优先；不能把单卡一次峰值外推为全系列结论，也不因缺跑分断言回退。

## 建议测试
按 docs/TESTING.md 同机同对端同文件多轮 A/B，记录系统、驱动、硬件 ID、信道、方向和模式。重排变更先看 rtw89radio/tests/rtw89_selftest.cpp 的 4095 回绕、去重与 DELBA 等离线用例，再要求相关硬件验证吞吐和持续联网。
