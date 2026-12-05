# nekodrop diagnostic report

Generated 2026-12-05 20:20.

## Summary

- Mode: Concurrent
- Card: Intel Wi-Fi 6E AX210
- Last AirDrop engine error: `19:02:11.002 OSError: [WinError 10013] bind failed`

## Network

Windows IPv6 TCP exclusions cover 9 of 27 AirDrop receiver ports, including 8771. The engine tries other ports if binding fails.

## Discovery timeline

```
2026-12-05 20:16:10 starting: boot (concurrent mode)
2026-12-05 20:16:16 radio: ready on channel 149
```

<details>
<summary>engine.log (last 150 lines)</summary>

```
19:02:11.002 OSError: [WinError 10013] bind failed
20:17:33.003 {"event":"peer","name":"<DEVICE-1>"}
```
</details>
