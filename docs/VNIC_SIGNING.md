# NekoDrop Virtual Ethernet Driver (`nekodrop_vnic`) — Signing & WHQL Guide

`driver/vnic/nekodrop_vnic.sys` is a minimal KMDF 1.31 + NetAdapterCx 2.1 virtual Ethernet miniport driver (`ROOT\NEKODROP_VNIC`, `*IfType = 6` / `IF_TYPE_ETHERNET_CSMACD`, `*MediaType = 0`, `*PhysicalMediaType = 14`).

Because `nekodrop_vnic.sys` is a kernel-mode driver, Windows Code Integrity enforces signing:
- **Local development & testing**: signed with a local self-signed code-signing certificate with Windows Test Signing enabled (`bcdedit /set testsigning on`, Secure Boot disabled).
- **Production release**: submitted to **Microsoft Partner Center (Hardware Dev Center)** for **Attestation Signing** (minimum for Windows 10/11 x64 with Secure Boot & HVCI enabled) or full **WHQL HLK Certification** (recommended for Windows Update / broad enterprise deployment).

> [!IMPORTANT]
> Never bypass Secure Boot, patch kernel code integrity, or ship test-signed kernel drivers to end users. When `nekodrop_vnic` is not installed or cannot load (for example on a Secure Boot machine before Microsoft signing is completed), `iwxradio` / `mtradio` / `mtkradio` and `installer/install.ps1` automatically fall back to OpenVPN's Microsoft-signed `tap-windows6` (`tap0901.sys`).

---

## 1. Local Build & Test-Signing Workflow

### Prerequisites
- Visual Studio 2022 / Build Tools 2022 (MSVC x64)
- Windows SDK 10.0.26100.0 (includes `signtool.exe`)
- Windows Driver Kit (WDK) 10.0.26100.x — either installed system-wide or unpacked via `scripts\fetch-deps.ps1` (`third_party\wdk-nuget\wdk\c`, containing KMDF 1.31, NetAdapterCx 2.1, `stampinf.exe`, `infverif.exe`, `Inf2Cat.exe`)
- For local loading only: UEFI Secure Boot disabled and Test Signing enabled:
  ```powershell
  bcdedit /set testsigning on
  # Reboot once so Windows enters Test Mode
  ```

### Build, Validate INF, and Test-Sign
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File driver\vnic\build.ps1 -TestSign -BuildSelfTest
```
What `driver\vnic\build.ps1` runs:
1. Compiles `driver\vnic\vnic.c` as Release x64 with `/W4 /WX /GS /guard:cf /kernel` and `POOL_NX_OPTIN=1` (`NonPagedPoolNx`, HVCI-compatible).
2. Links `nekodrop_vnic.sys` with `/INTEGRITYCHECK /GUARD:CF /SUBSYSTEM:NATIVE,10.00`.
3. Stamps `DriverVer` via `stampinf.exe`.
4. Validates Universal Windows Driver compliance via **`infverif.exe /w`** (0 errors, 0 warnings).
5. Generates `nekodrop_vnic.cat` via `Inf2Cat.exe /os:10_X64 /uselocaltime`.
6. Signs `nekodrop_vnic.sys` and `nekodrop_vnic.cat` with SHA-256 (`signtool.exe`) using the local test certificate (`CN=nekodrop driver (signed on this PC)`) and exports `nekodrop-signing.cer`.
7. Compiles `driver\vnic\build\vnic_selftest.exe`.

### Install & Verify Locally (Elevated PowerShell)
```powershell
# 1. Trust the local test certificate (required once on the test PC)
Import-Certificate -FilePath driver\vnic\build\package\nekodrop-signing.cer -CertStoreLocation Cert:\LocalMachine\Root
Import-Certificate -FilePath driver\vnic\build\package\nekodrop-signing.cer -CertStoreLocation Cert:\LocalMachine\TrustedPublisher

# 2. Install driver, migrate legacy TAP adapter if needed, create & configure "nekodrop"
powershell -NoProfile -ExecutionPolicy Bypass -File installer\setup-vnic.ps1 -VnicInf driver\vnic\build\package\nekodrop_vnic.inf

# 3. Run driver & data-plane self-test (verify IfType=6, MAC override, TX/RX, crash cleanup)
.\driver\vnic\build\vnic_selftest.exe --adapter nekodrop
```

---

## 2. Microsoft Partner Center — Attestation Signing & WHQL Submission Checklist

### Requirements
- A **Microsoft Partner Center Hardware Program** account
- An **EV Code Signing Certificate** (hardware token / cloud HSM) linked to the Partner Center account

### Step 2.1: Build the Clean WHQL Submission `.cab`
Run `build.ps1` **without** `-TestSign` and **with** `-WhqlCab`:
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File driver\vnic\build.ps1 -WhqlCab -Version 1.0.0.1
```
Output: `driver\vnic\build\whql\nekodrop_vnic_whql.cab`, generated from `nekodrop_vnic.ddf` containing:
- `nekodrop_vnic\nekodrop_vnic.inf` (passes `InfVerif /w`, `PnpLockdown = 1`, `DefaultDestDir = 13`)
- `nekodrop_vnic\nekodrop_vnic.sys` (Release x64, `/INTEGRITYCHECK`, `/GUARD:CF`, `NonPagedPoolNx`, HVCI-ready)
- `nekodrop_vnic\nekodrop_vnic.pdb` (for Partner Center crash/symbol diagnostics)

> Note: Do **not** include a test-signed `.cat` inside the submission `.cab`; Microsoft Partner Center generates and signs the production `.cat`.

### Step 2.2: EV-Sign the Submission `.cab`
Sign the `.cab` with your EV certificate and an RFC 3161 timestamp server:
```powershell
signtool.exe sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /sha1 <EV_CERT_THUMBPRINT> `
  driver\vnic\build\whql\nekodrop_vnic_whql.cab
signtool.exe verify /pa /v driver\vnic\build\whql\nekodrop_vnic_whql.cab
```

### Step 2.3: Submit to Microsoft Partner Center
1. Sign in to [Partner Center — Hardware](https://partner.microsoft.com/dashboard/hardware).
2. Choose **Submit new hardware** -> select **Attestation signing** (or upload an **HLK `.hlkx`** package for full WHQL certification).
3. Upload the EV-signed `nekodrop_vnic_whql.cab`.
4. Select target OS signatures:
   - **Windows 10, Client, version 2004 / 21H2 / 22H2 (x64)**
   - **Windows 11, Client, version 21H2 / 22H2 / 23H2 / 24H2 / 25H2 (x64)**
5. Submit and wait for Microsoft signing (typically 10–30 minutes for Attestation Signing).
6. Download the Microsoft-signed driver zip (`nekodrop_vnic.inf`, `nekodrop_vnic.sys`, `nekodrop_vnic.cat`).

### Step 2.4: Verify Production Package Before Release
```powershell
signtool.exe verify /kp /v nekodrop_vnic.sys
signtool.exe verify /kp /v /c nekodrop_vnic.cat nekodrop_vnic.inf
signtool.exe verify /kp /v /c nekodrop_vnic.cat nekodrop_vnic.sys
```
Verify:
- Signer chain terminates at **Microsoft Windows Hardware Compatibility Publisher** (or **Microsoft Third Party Component CA** for Attestation).
- `installer\install.ps1` detects the valid production Authenticode signature on `nekodrop_vnic.sys` and preserves it untouched (never overwrites it with the local self-signed certificate).

### Step 2.5: Optional Full WHQL HLK Test Checklist
If upgrading from Attestation Signing to full WHQL certification:
- [ ] **Hypervisor Code Integrity (HVCI) Readiness Test** — Driver uses `POOL_NX_OPTIN=1` + `ExInitializeDriverRuntime(DrvRtPoolNxOptIn)` + `POOL_NX_ALLOCATION` lookaside pool and `/GUARD:CF`.
- [ ] **Driver Verifier** (Standard Settings + Special Pool + Pool Tracking + Force IRQL Checking + I/O Verification) — verify zero leaks and zero violations across open/close, link up/down, TX/RX traffic, and forced process termination.
- [ ] **Device Fundamentals (DevFund)** — PnP remove/rebalance, sleep/resume (`S0ix` / `S3`), disable/enable cycle (`NetworkAddress` property change).
- [ ] **INF Verification (`InfVerif /w` + `InfVerif /h`)** — 0 errors.
