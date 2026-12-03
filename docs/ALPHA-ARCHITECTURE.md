# alpha: architecture slimming plan / 架构精简计划

Branch `alpha` only. Nothing here ships in stable or preview releases until it
has been tested on hardware and merged deliberately.

## Where the weight is (2026-12-04)

| Area | Lines | Problem |
|---|---|---|
| `app/client/App.cs` | 2377 | One class owns startup, tray, the self-test switch, every protocol's wiring and every send/answer/cancel path. Each path repeats `if Mta… else if LocalSend… else if bridge…` by ID prefix. |
| Protocol engines | MTA 2334, LocalSend 1235, Quick Share 682+1088, Huawei | All five are created at start, whether enabled or not. |
| `app/service/Supervisor.cs` | 3043 | Mode state machine, radio launch, Wi-Fi joining, scans and give-back in one class. |
| Radios (C++) | iwx 26k, mt 10k, mtk 6.5k, rtw89 | Hardware-specific; **out of scope** for alpha (changes here can break users' networks). |

## Goals

1. **Modular protocols.** One `IShareProtocol` contract (owns its peer and
   request IDs, apply/look/answer/cancel/send, events) and a `ProtocolHost`
   that routes by ID. App code asks the host instead of naming each engine.
   Adding a protocol means one adapter class, not edits in a dozen places.
2. **Load on demand.** A protocol object is created the first time it is
   enabled and disposed when it is turned off, so a disabled protocol costs
   no BLE scan, socket, Python worker or memory.
3. **Detect automatically.** Each protocol states its requirements (BLE
   peripheral role, bundled Python runtime, an IPv4 LAN). The host checks them
   before creating it, logs one capability line at start, and skips what the
   machine cannot run instead of failing later.
4. **Slimmer App.** Self-test dispatch becomes a table; protocol plumbing moves
   into the host. Behaviour of every existing path stays the same.

## Steps

| # | Change | Check |
|---|---|---|
| 1 | Self-test switch in `Main` → `SelfTests` table | all client self-tests |
| 2 | `IShareProtocol`, adapters for MTA / LocalSend / Quick Share / Huawei, `ProtocolHost`; App routes answer/cancel/send/look/apply through it | build, all self-tests |
| 3 | Lazy creation + dispose on disable in the host | build, self-tests, manual toggle test |
| 4 | Requirements + capability probe, one log line, skip unavailable | build, self-tests |
| 5 | Service: split `Supervisor` (later, separate step) | service self-test |

AirDrop (the out-of-process engine with its own start/stop and retiring
process) stays the default route for IDs no other protocol owns; it moves
behind the same contract only after steps 2–4 have been tested.

## Not verified

Steps are checked with builds, self-tests and CI. Real-device testing of each
protocol is still needed before anything here is merged to `main`.
