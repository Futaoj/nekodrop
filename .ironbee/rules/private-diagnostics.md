---
kind: check
paths:
- rust/**
- ui/src/**
- sdk/**
- plugins/**
- installer/**
- scripts/**
- iwxradio/**
- mtkradio/**
- mtradio/**
- rtw89radio/**
- radiocommon/**
- driver/**
- .github/workflows/**
- .github/report-fixture/**
- app/shellext/**
categories:
- security
- correctness
---
跟踪日志、异常、MCP 输出、报告、通知与 CI artifact 的真实数据来源。避免泄露口令、密钥、令牌、Cookie、联系人、验证码、ANCS 内容、SSID、地址和可识别路径。只保留定位所需的阶段、脱敏 ID 与错误码；检查嵌套 JSON、错误回显与调试分支。建议用合成标记做脱敏回归，评论不得复述真实敏感值。
