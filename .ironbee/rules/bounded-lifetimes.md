---
kind: check
paths:
- rust/**/*.rs
- ui/src/**
- sdk/**
- plugins/**
- installer/**
- scripts/**
- app/shellext/**
- iwxradio/**
- mtkradio/**
- mtradio/**
- rtw89radio/**
- radiocommon/**
- driver/**
categories:
- correctness
---
沿获取→使用→取消/超时→释放检查任务、锁、HANDLE、订阅、临时 WLAN 配置、文件、子进程及无线电持有。注意 shutdown、热拔插、重连和旧 generation 的迟到回调。不得在 Tokio worker 或 GPUI 事件线程中无界等待、同步网络/磁盘或持锁跨越相互依赖的 await。对重试风暴、慢读者阻塞、无界队列、逐帧复制等给出触发频率、资源上界或可测对照，避免无依据的微优化。
