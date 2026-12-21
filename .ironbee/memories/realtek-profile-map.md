---
paths:
- iwxradio/**
- mtkradio/**
- mtradio/**
- rtw89radio/**
- radiocommon/**
- driver/**
- rust/crates/nekodrop-service/**
- rust/crates/nekodrop-contracts/**
- scripts/build-radio*.ps1
- installer/*.ps1
- docs/COMPATIBILITY*.md
- docs/ADDING-A-CARD.md
categories:
- correctness
- editorial
---
service/src/card_catalog.rs：10EC:C852 RTL8852CE、C822 RTL8822CE、B852/B85B RTL8852BE、C821 RTL8821CE，及 USB 2357:0150 RTL8832CU、0BDA:C820 RTL8821CU、0BDA:C811 RTL8811CU 走 nekodrop-radio-rtl.exe。10EC:8922/892B 对应 RTL8922AE/VS，走独立 rtw89radio / nekodrop-radio-rtw89.exe。B851 不是 B852。#625 中，未找到 2 MiB 块仍可能用单页；v3.6.0 识别最终碎片错误并提示重启，没有改变 DMA 分配策略。
