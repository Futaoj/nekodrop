---
kind: check
paths:
- rust/**/*.rs
- plugins/**/*.rs
categories:
- correctness
- security
---
从实际可达的外部输入、I/O 失败和关机路径跟踪 Result、Option、索引、长度计算与转换。指出会导致进程退出、误报成功、丢失数据或跳过清理的 unwrap、静默丢错与 panic；不机械禁止测试断言或已证明的不变量。检查 unsafe 的缓冲区长度、对齐、初始化、别名、指针和回调有效期、Win32 错误码及所有权；跨 FFI 不允许 unwind 逃逸。不得让异常覆盖原始故障。
