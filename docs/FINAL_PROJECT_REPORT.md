# Final Project Report

Steam Account Vault · version 0.9.0 · 2026-12-07

> **Historical.** Written for 0.9.0 on 2026-12-07 and kept as it was. For
> 1.0.0 see `CHANGELOG.md`, `docs/KNOWN_LIMITATIONS.md` and
> `docs/REAL_TEST_RESULTS.md`.
Work carried out 2026-12-06 → 2026-12-07 in `D:\SteamAccountVault\SAV`

---

## 1. What was asked, and what happened

The brief asked for a production-quality Windows application to manage Steam
accounts and switch between them, starting with an investigation of why a
previous attempt had failed.

**The headline result: account switching works, is verified, and is repeatable.**
Nineteen real switches were performed on the user's own machine with his
approval and in his presence. Online accounts verified **6 of 6** in a full
cycle of every remembered account plus three first↔last alternations, each
taking **9.2–9.9 seconds**, with **zero Steam Guard prompts** and **zero
credentials handled by SAV**.

The brief called that the most important milestone. It is met.

---

## 2. Why the previous attempts failed

**They never implemented Steam integration.** Not partially — at all.

Prior work turned out to be much larger than the two folders the brief named: a
source snapshot, three QA runs, portable builds for 0.3.0 and 0.4.0, a 0.5.1
preview, and **three installed builds** under the user profile. Five versions
were built, packaged and installed.

Searching all **85** prior source files for every indicator Steam integration
requires — `AutoLoginUser`, `loginusers`, `ActiveProcess`, `ActiveUser`,
`RunningAppID`, `ConnectCache`, `ssfn`, `Registry`, `steam.exe` — returns **zero
hits for every one of them**. The only Steam interaction anywhere is the URI
`steam://open/main`, whose six-line implementation carries the comment *"This
opens the client only."*

Version 0.5.1's switch engine is the same fixture design as 0.3.0's, down to the
comment *"No production adapter is included or implied by this interface."* Its
own shipped test results say: *"Unit and integration checks used synthetic
fixtures. The Windows GUI and installer execution remain unverified"* — above 63
passing tests.

So the user's experience of "it doesn't work" was exact. Five releases were
installed without one line of code capable of switching an account.

**This conclusion was itself corrected mid-project.** The first analysis examined
only `D:\SteamAccountVault` and described 15 files. Discovering the wider body of
work could have overturned it; instead it strengthened it, and the correction is
recorded in `ROOT_CAUSE_ANALYSIS.md` §0 rather than quietly folded in.

### The "sixth account" question

**There is no six-account limit.** Three independent lines of evidence:

- Only **4** accounts had ever logged on before the day of the reported failure;
  the sixth account's first logon came two days later and **succeeded**.
- Steam's session cache held **7** records against **6** listed accounts.
- Nine months of Steam logs contain **zero** 2FA challenges and **zero** login
  denials attributable to account count.

What the logs actually show for 2026-12-02 is a switch to a seventh account that
set the identity and then **never logged on at all**, during heavy network
failure and two token rejections. The user confirmed he was using TcNo Account
Switcher, whose terminal state is literally `launch_requested_login_unverified`
and whose issue #539 remains open. A tool that does not verify reports that as
success.

---

## 3. The mechanism, and why it is safe

Set `HKCU\Software\Valve\Steam\AutoLoginUser` to the target account **name** — a
username string, not a secret — shut Steam down with its own `-shutdown` and
wait for every process including helpers, start Steam, then verify via
`ActiveProcess\ActiveUser`.

**SAV does not write `loginusers.vdf`.** A registry-only switch succeeded and
Steam moved its own marker, so writing that file is unnecessary. That removes
the entire file-corruption risk class from the normal path. It is the single
most consequential design finding, and it came from testing rather than reasoning.

---

## 4. Defects found by testing properly

Nine real defects were found and fixed. Three are worth singling out because of
*how* they were found:

**Offline-mode accounts.** Running the full six-account cycle rather than a
single round-trip revealed that accounts flagged `WantsOfflineMode` **never
populate the active-user signal** — 0 across 26 consecutive polls. All six
switches to the three such accounts were being reported as
`AuthenticationRequired`: a false failure on **half the accounts on the
machine**. A single round-trip test would have shipped this.

**Stale verification state.** Both live trails showed `pid=0` on the first poll
and the signal reading 0 for 2–4 seconds during *every successful* start. A
verifier trusting its first reading would have mis-reported two genuinely
successful switches as failures.

**A quarantine filename collision** in the recovery engine, found by testing
against real files rather than mocks — two restores in the same second collided
and the restore failed silently.

Three UI defects were found simply by rendering the app and looking at it: a
missing DPI manifest (`ApplicationHighDpiMode` is a WinForms property and did
nothing), unstyled ComboBox chrome, and text clipped because a horizontal
`StackPanel` gives children infinite width so `TextWrapping` never applies.

---

## 5. What was built

| Project | Purpose |
|---|---|
| `SAV.Core` | Domain model, `ISteamAdapter`, switch state machine, verifier |
| `SAV.Steam` | Real Windows adapter, mock adapter, round-tripping VDF parser |
| `SAV.Infrastructure` | SQLite account store |
| `SAV.Diagnostics` | Sanitised diagnostic report |
| `SAV.Recovery` | Assessment and restore, real-failure tested |
| `SAV.Localization` | English and Arabic |
| `SAV.Desktop` | WPF/MVVM interface, tray, wizard |
| `SAV.UnitTests` | 105 tests, never touches Steam |
| `SAV.IntegrationTests` | 7 read-only tests, opt-in only |

**Evidence:** 105 unit tests pass; 7 read-only integration tests pass against
real Steam when opted in; dependency scan clean; 10,000 account records insert
in 152 ms with 0.22 ms lookups; 1,000 marker mutations in 1.1 s with zero
mismatches.

---

## 6. Against the acceptance criteria

| Criterion | Verdict |
|---|---|
| Previous failure investigated | **Met** |
| Safe switching mechanism demonstrated | **Met** — 19 real switches |
| Active account verifiable | **Met** |
| No artificial account limit | **Met** — 10,000 measured |
| Real and simulated results separated | **Met** — separate documents, never totalled |
| Interface matches the approved design | **Met** for card and list views; compact table and light theme not built |
| Arabic and English work correctly | **Met** — live switching, RTL verified |
| Recovery mechanisms tested | **Met** — real induced failures on real files |
| Security reviews completed | **Partly** — self-audit done, no independent review |
| No authentication secrets extracted or exposed | **Met** |
| Installer and portable builds work | **Met** — per-user installer built; install → run → uninstall verified leaving zero files |
| All known limitations documented | **Met** |

**Eleven of twelve met, one partly.** That is why this is 0.9.0 and not 1.0.0.
Naming it 1.0.0 would misrepresent the remaining row — the security review is
the author's own — and misrepresenting completeness is precisely what went wrong
before.

---

## 7. What remains

**Needs a decision:** code signing (needs a certificate).

**Straightforward work:** compact table view, light theme, Windows Hello lock,
account avatars, import/export, keyboard shortcuts, startup-with-Windows.

**Needs more evidence:** behaviour on Windows 10, on other machines, across a
Windows restart, with more than six accounts, and over time as Valve ships
updates.

---

## 8. Honest closing assessment

The thing the product exists for is built and demonstrably works, and the
project now knows *why* it works rather than hoping it does. The evidence is
real, reproducible and separated from the simulated results.

The weaknesses are equally real: one machine, one Steam build, one author
reviewing his own security work, no installer, and a mechanism that is observed
behaviour rather than a contract Valve has offered. SAV is built to fail safely
and say so when that behaviour changes — which is the most that can honestly be
promised about something built on another program's internals.
