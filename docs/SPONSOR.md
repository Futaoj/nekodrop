# Hardware Adaptation Fund Charter & Public Ledger

English · [简体中文](SPONSOR.zh-CN.md) · [Back to README](../README.en.md)

Porting and validating Wi-Fi drivers for nekodrop requires real hardware across many vendors and chip revisions — far more cards than a single maintainer owns. This community-funded pool exists **primarily to subsidize Wi-Fi card purchases for contributors who port, fix, and test adapters on real Windows hardware**, with all income and payouts recorded publicly on this page.

- **Buy Me a Coffee (Global)**: https://buymeacoffee.com/nanohana
- **Afdian 爱发电 (China / WeChat Pay & Alipay)**: https://afdian.com/a/nanohana

---

## 1. Purpose & Scope

1. **Voluntary, non-commercial donations**
   - All sponsorships are voluntary gifts supporting open-source development. They do not create an employment or contracting relationship, commercial warranty, or guaranteed feature timeline, and are non-refundable once received.
   - Funds are held in custody by project maintainer [@zheznanohana](https://github.com/zheznanohana) and accounted for transparently on this page.
2. **Spending priorities**
   - **Priority 1 (Core purpose)**: Subsidize community contributors purchasing target Wi-Fi adapters (plus necessary accessories such as M.2-to-PCIe risers or antennas) to add support for new cards, resolve major regressions, or promote existing cards up the support tiers.
   - **Priority 2 (Surplus only)**: Only when funds exceed all approved contributor allocations may surplus balance be used for maintainer test hardware (uncovered adapters or test devices), code-signing certificates, or essential project infrastructure. Any such expense is announced and logged publicly here as well.

---

## 2. Contributor Hardware Subsidy Process

To ensure limited community funds avoid duplicate purchases or dead-end chips, hardware subsidies follow a **Pre-approval → Purchase & Develop → Verify & Reimburse** workflow:

### Step 1: Pre-approval (check before buying)
- Open a GitHub Issue (or claim an existing card Issue) detailing:
  1. Target adapter model, chipset, and known PCI ID (see [Card compatibility](COMPATIBILITY.md) and [Card status](CARDS.md));
  2. Estimated purchase cost (including essential accessories and shipping);
  3. Porting plan (reusing an existing backend vs. new port) and available test setup (Windows build + Apple device).
- Once the maintainer verifies that **upstream firmware and an open driver path exist**, **no duplicate claim is active**, and **fund balance covers the estimate**, the maintainer publicly replies on the Issue with **"Approved + subsidy cap"** to reserve the allocation.
- Hardware purchased without prior approval is not guaranteed reimbursement (though the maintainer may grant retroactive reimbursement at discretion if a high-quality PR is merged and surplus funds allow).

### Step 2: Verification & Reimbursement
- **Full actual-cost reimbursement (up to the approved cap)**:
  - A PR is reviewed and merged achieving **two-way AirDrop on real hardware** plus **clean Windows Wi-Fi recovery** (reaching at least `Silver` tier in the README compatibility table, or fixing/promoting an existing `Bronze`/`Silver` card);
  - Accompanied by a redacted diagnostic report, throughput measurements, and relevant documentation updates.
- **Good-faith blocker fallback**:
  - If real-hardware testing reveals a genuine, currently insurmountable firmware or hardware blocker, contributors who deliver thorough, reproducible diagnostic logs, reverse-engineering notes, and a blocker write-up in `docs/` (saving future contributors from hitting the same wall) remain eligible for full or agreed partial hardware reimbursement.
- **Ineligible cases**:
  - Claims with no meaningful code, testing logs, or progress. Allocations inactive for more than 30 days without prior extension notice are automatically released back to the pool.

### Step 3: When Fund Balance Is Zero or Insufficient
The fund operates strictly on a **pay-as-available, no-overdraft** basis; the maintainer is **under no obligation to pay out of pocket**. If the current balance is zero or does not cover the full card price, one of three options is agreed upon upfront on the Issue and logged below:

1. **Listed for community funding (recommended)**: After confirming technical feasibility, the target card, contributor, and budget are listed in the active queue below. Community users who want support for that card can donate toward the pool, and **the contributor only purchases the card once the target amount is reached** — zero upfront risk for either side.
2. **Partial subsidy capped at current balance**: If partial funds are available and the contributor is willing to cover the remainder, the Issue explicitly caps the reimbursement at the available balance, settled immediately upon PR verification.
3. **Self-fund first, pro-rata reimbursement queue (no timeline guarantee)**: If contributors choose to buy cards and complete ports before funds arrive, once each PR is verified and merged the claim enters the public **Verified / Awaiting Funds** queue. **When multiple verified claims are pending and available funds cannot cover them all in full, payouts are distributed proportionally based on each claim's remaining unpaid approved amount** (for example, if Contributor A has ¥120 unpaid and Contributor B has ¥80 unpaid and ¥100 arrives, A receives ¥60 and B receives ¥40; any remaining unpaid balance stays in the queue for future pro-rata rounds until each claim reaches its actual-cost cap). This carries no guaranteed timeline and no personal liability on the maintainer.

### Step 4: Payout & Hardware Ownership
- After verification, the contributor privately shares a redacted purchase receipt (hiding personal address/phone) and payout details. The maintainer reimburses the actual cost (up to the cap) within **7 days** and updates this ledger.
- **Hardware ownership**: Once reimbursed, **the Wi-Fi card belongs to the contributor** and does not need to be returned. Contributors are encouraged to keep it for future regression testing, or optionally pass it along to another community tester if no longer needed.

---

## 3. Transparency Principles

1. **Open ledger**: Total net income (after platform processing fees), total disbursements, and current balance are updated regularly on this page whenever new funds arrive or payouts are made.
2. **Traceable payouts**: Every hardware reimbursement links directly to the corresponding GitHub Issue / PR and target adapter model.
3. **Privacy**: Incoming donations are logged in periodic summaries or using the supporter's public platform handle only (never personal payment details). Contact the maintainer anytime to stay anonymous or update your display name.

---

## 4. Public Ledger

> Last updated: `2026-12-04`

### Balance Summary

| Platform / Currency | Net Income | Total Payouts | Current Balance |
|---|---:|---:|---:|
| Afdian (CNY) | `¥0.00` | `¥0.00` | `¥0.00` |
| Buy Me a Coffee (USD) | `$0.00` | `$0.00` | `$0.00` |

### Active Allocations / Funding & Reimbursement Queue

| Date | Contributor | Target Card | Budget / Cap | Issue / PR | Status (Funding / In Progress / Verified - Awaiting Funds) |
|---|---|---|---:|---|---|
| — | *None yet* | — | — | — | — |

### Income Log

| Date | Platform | Supporter / Note | Net Received | Running Balance |
|---|---|---|---:|---:|
| `2026-12-04` | — | Fund initialized | `¥0.00` / `$0.00` | `¥0.00` / `$0.00` |

### Payout Log

| Date | Currency | Recipient / Purpose | Amount | Issue / PR | Status |
|---|---|---|---:|---|---|
| — | — | *No payouts yet* | — | — | — |

---

*This charter may be updated as the project evolves; all revisions remain publicly visible in Git history.*
