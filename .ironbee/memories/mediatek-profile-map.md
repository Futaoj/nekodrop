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
service/src/card_catalog.rs 和 radio_backends.rs 分两条路径：mtradio / nekodrop-radio-mt.exe 对应 MT7902 (7902)、MT7925 (7925/0717，含 RZ717)、实验 MT7927 (7927/6639/0738，含 RZ738)。mtkradio / nekodrop-radio-mtk.exe 对应 Mt792x：MT7920 (7920)、MT7921 (7961/0608，含 RZ608)、MT7922 (7922/0616，含 RZ616；目录还有 0B48:7922)。#623 的 MT7921 TX 聚合改进不是 #620 MT7922 交还后 Code 10 的修复。MT7927 兼容表标为按需模式。
