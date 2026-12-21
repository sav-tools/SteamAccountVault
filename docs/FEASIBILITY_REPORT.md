# Feasibility Report — Phase 0 gate

> **Historical record, 2026-12-06.** Kept as it was written; later work changed some of
> what it says. For the current state see `KNOWN_LIMITATIONS.md` and
> `REAL_TEST_RESULTS.md`.

Date: 2026-12-06
Machine: Windows 11 Pro 10.0.26300
Steam bootstrapper 11.23.65.88 · Steam client build 1794536281
Prototype: `prototype/SteamAccountVault.psm1` (PowerShell — needs no .NET SDK)

**Simulated and real evidence are separated throughout. Nothing in this document
is an estimate. Every number was measured.**

---

## 1. Gate verdict

**THE GATE IS PASSED.** A real, verified, repeatable account switch was executed
on 2026-12-06 with the user's approval and in their presence. Full evidence:
[`REAL_TEST_RESULTS.md`](REAL_TEST_RESULTS.md).

| | Status |
|---|---|
| Mechanism identified for safe, supported account switching | **Yes** |
| **Real end-to-end switch executed and verified** | **Yes — both directions** |
| Steam Guard / credentials involved | **No** — plain `'OK'` logons from Steam's own remembered sessions |
| Capabilities verified against real Steam | **7 of 9** |

Headline numbers from the live runs: `acct-A` → `acct-B` → `acct-A`, each
`Completed` with `VerifiedActive = True`, **~12 s and ~10 s** end to end, Steam
shutting down gracefully in **4.7 s** both times.

The two capabilities still unverified are the authentication-required state
(no prompt occurred, because both sessions were valid) and induced failure
handling. Neither blocks building the application.

**One finding changed the design.** A **registry-only** switch succeeded, and
Steam **itself** rewrote `loginusers.vdf` to move the `AutoLogin` marker. SAV
therefore does not need to write that file at all, and no longer does by
default — removing the entire file-corruption risk class from the normal path.

## 2. The mechanism

Steam exposes account selection through two pieces of **non-secret metadata**:

1. `HKCU\Software\Valve\Steam` → `AutoLoginUser` (string: the account *name*) and
   `RememberPassword` (DWORD).
2. `config/loginusers.vdf` → a per-account `AutoLogin` marker.

Setting both to name the target, then restarting Steam, makes Steam sign in as
that account using **its own** stored session. SAV never sees, copies or needs the
credential.

Observed consistency on this machine, which is what makes the mechanism credible:

```
HKCU AutoLoginUser         = <opaque label acct-aa50>
loginusers.vdf AutoLogin=1 on account acct-A
ActiveProcess\ActiveUser    converts (AccountID + 76561197960265728) to acct-A
```

All three name the same account. `ActiveUser` is the live truth of who is signed
in. Full identifiers are deliberately not recorded in this repository.

### What SAV touches, and what it must never touch

| Item | SAV | Why |
|---|---|---|
| `HKCU\...\AutoLoginUser`, `RememberPassword` | **writes** | Account selection. A username is not a secret. |
| `config/loginusers.vdf` `AutoLogin` marker | **writes** | Which account is marked active. |
| `config/config.vdf` | reads only | `Accounts` → SteamID map. *TcNo rewrites this file; SAV does not.* |
| `local.vdf` `ConnectCache` | **counts keys only** | Session records. Values never read. |
| `ssfn*` files | never | Authentication material. |
| Steam process memory | never | Authentication material. |

This satisfies the security constraint: **authentication secrets stay entirely
under Steam's control.**

---

## 3. Verified against real Steam (not simulated)

Captured in a local evidence file that is not published (it describes the test machine).

| # | Required capability | Result |
|---|---|---|
| 1 | Detect the installed Steam client | **Pass** — `C:\Program Files (x86)\Steam`, bootstrapper 11.23.65.88, **client build 1794536281** read from `bootstrap_log.txt` (the bootstrapper's file version is not the client build) |
| 2 | Detect whether Steam is running | **Pass** — running, PID observed, 7 helper processes |
| 3 | Identify the active account | **Pass** — `ActiveUser` resolves to `acct-A`, matching the `AutoLogin=1` row and the registry |
| 4 | Discover remembered accounts (non-sensitive only) | **Pass** — 6 accounts with name, persona, flags, last-seen |
| 5 | Detect that Steam requires new authentication | **Still not observed** — no prompt occurred, both sessions being valid. The `ActiveUser==0` startup phase *was* observed live and correctly not treated as a prompt |
| 6 | Initiate the supported switching workflow | **Verified live, both directions** |
| 7 | Start Steam normally | **Verified live** |
| 8 | Detect whether the requested account became active | **Verified live, both directions** |
| 9 | Fail without corrupting Steam or user data | **Partly** — nothing corrupted across two live runs; no failure deliberately induced |

### Preflight, verified live

```
RunningAppID = 0            -> no game running, safe to proceed
VDF round-trip gate: ok=True, byte-identical, 1286/1286 bytes
preflight vs active account      -> CanSwitch=True  + "already active" warning
preflight vs unknown account     -> CanSwitch=False "not in Steam's remembered list"
preflight vs other remembered    -> CanSwitch=True, resolved to acct-C
```

### Dry run against the real file, provably inert

```
Outcome: DryRunOk
Planned loginusers.vdf changes:
  - AutoLogin 1->0 on acct-A
  - AutoLogin 0->1 on acct-C
Planned registry: AutoLoginUser=<acct-0fbc>, RememberPassword=1
Planned: steam.exe -shutdown, wait for exit, relaunch, verify ActiveUser

After the dry run:
  loginusers.vdf mtime  unchanged (12/6/2026 6:29:51 PM)
  AutoLoginUser         unchanged
  Steam                 still running
  Active account        unchanged (acct-A)
```

---

## 4. Safety properties (how SAV avoids corrupting Steam)

1. **Round-trip gate.** Before any write, SAV parses `loginusers.vdf` and
   re-serializes it. If the output is not byte-identical to the input, the file
   uses a construct the parser does not model and SAV **refuses to write**.
   Verified on the real file: 1286 → 1286 bytes, identical.
2. **Diff guard.** After computing the mutation, SAV compares old and new line by
   line and aborts if any line other than an `AutoLogin`/`MostRecent` marker
   differs, or if the line count changes.
3. **Backup first**, to `%LOCALAPPDATA%\SteamAccountVault\backups\`. Steam's own
   `loginusers.vdf_last` is never overwritten by SAV.
4. **Atomic replace** — write to a temp file, then `Move-Item -Force`.
5. **Restore on failure.** Any error during the write restores the backup.
6. **Graceful shutdown only** — `steam.exe -shutdown`, then wait for **both
   `steam.exe` and every `steamwebhelper.exe`** to exit, plus a settle delay.
   **Never `taskkill`.** This is the specific difference from TcNo, whose open
   issue #539 is a kill-and-relaunch race.
9. **The file is re-read after Steam exits**, and both gates re-run, before any
   write. Steam rewrites `loginusers.vdf` around logon and shutdown (observed:
   file mtime 18:29:51 against a logon at 18:29:50), so a mutation computed
   before shutdown would clobber whatever Steam wrote on its way out.
10. **The previous `AutoLoginUser` is saved and restored** on failure, not just
   the file.
11. **Stale state is never trusted as verification.** A reading counts only once
   a live `steam.exe` is present whose pid differs from the pre-shutdown pids,
   and a decision needs several consecutive identical readings.
7. **Refuses to run while a game is running** (`RunningAppID != 0`).
8. **Never reports unverified success.** Outcomes are `Completed`,
   `AuthenticationRequired`, `IdentityMismatch` or `Unverified` — and
   `VerifiedActive` is true only on an exact `ActiveUser` match.

---

## 5. Simulated results (synthetic fixtures only — no real Steam involved)

`prototype/Run-Tests.ps1` — **42 passed, 0 failed**, exit code 0.

Coverage: VDF parsing (current and legacy schema, unknown-key preservation,
malformed input), the mutation function (marker flipping, legacy-marker
maintenance, not inventing `MostRecent`, absent-key insertion, target-missing and
no-`users` errors, no-op when already active), opaque masking, identity math,
capacity, backup/restore/corruption handling, and **the verification state
machine driven by injected probes** — stale `ActiveProcess` holding the old
account and pid, a normal startup zero not being mislabelled as
`AuthenticationRequired`, a persistent zero that is, `IdentityMismatch`, the
`SteamDidNotStart` (TcNo #539) shape, torn readings needing stable repeats, and a
reused previous pid never counting as a fresh client.

### Capacity, measured

| Accounts | Parse (ms) | Mutate (ms) | Marker correct | Diff guard safe |
|---|---|---|---|---|
| 5 | 0.8 | 0.8 | yes | yes |
| 6 | 0.2 | 0.7 | yes | yes |
| 8 | 0.3 | 0.9 | yes | yes |
| 10 | 0.3 | 1.0 | yes | yes |
| 20 | 0.6 | 1.6 | yes | yes |
| 100 | 2.6 | 7.2 | yes | yes |
| 1,000 | 25.6 | 92.2 | yes | yes |
| 10,000 | 239.2 | 735.9 | yes | yes |

Scaling is linear. **No artificial account limit exists in the prototype**, and
10,000 records are handled in well under a second.

> **Superseded for the listing figure, 2026-12-13.** These numbers predate
> metadata encryption. Reading a record now costs three DPAPI calls, so
> listing 10,000 records takes about 4.6 s rather than 735.9 ms. The
> "no artificial limit" finding still stands and was re-checked. The current
> measurements are in `docs/CAPACITY.md`.

### Switch-operation stress

- **1,000 sequential marker mutations** across 10 fixture accounts: **1.1 s total,
  1.13 ms/op, 0 unsafe mutations, 0 identity mismatches.** Exactly one marker set
  after every single operation.
- **200 alternating first↔last** switches: consistent throughout.
- **100 repeated switches**: file length never drifted — no key duplication.

These exercise the mutation logic only — they are not real switches. They say nothing about real Steam
behaviour, and are not combined with the real-Steam results above.

---

## 6. The "unlimited accounts" question, answered honestly

Two different things must not be conflated:

- **Account records in SAV** — genuinely unlimited. 10,000 measured, linear
  scaling, no cap in code.
- **Steam's own remembered sessions** — Valve's behaviour, not SAV's.

Measured on this machine: `loginusers.vdf` lists **6** accounts while Steam's
`ConnectCache` holds **7** session records, and **7** accounts have `userdata`
folders. So Steam tracked more than six. **No six-account limit was found.**

But a remembered account is **not** a guaranteed-valid session. The log shows a
refresh token being rejected and cleared:

```
'Access Denied'  /  Clearing in-memory token - 15 (Access Denied)
```

after which that account needed fresh authentication. This is why SAV reports
`Previously Remembered` rather than `Ready` unless it can actually verify, and
why I will not promise unlimited remembered sessions. **Session retention is
Valve's to decide and can change without notice.**

---

## 7. What is still unproven

1. **The authentication-required state.** Needs an account whose session has
   actually expired. Cannot be manufactured honestly.
2. **Induced failure handling.** The restore path is unit-tested but has not been
   exercised against real files.
3. **More than two accounts in sequence**, and the 6 → 8 → 10 progression.
4. **Retention across a Windows restart.**
5. **An offline-flagged account** (`acct-C` carries `WantsOfflineMode=1`);
   whether `ActiveUser` is populated when Steam starts offline is unknown.
6. **TcNo #539 reproduction.** The user has confirmed TcNo was the tool in use on
   2026-12-02, which supports the diagnosis, but I have not reproduced the bug
   under instrumentation.
7. **Durability.** Two switches, one machine, one Steam build, two valid
   sessions, healthy network. Enough to build on; not a reliability guarantee.

## 8. Blockers — both now cleared

- **.NET SDK** — resolved. SDK **10.0.404** (LTS, support to 2028-11-14)
  installed user-local to `%LocalAppData%\Microsoft\dotnet` via the official
  `dotnet-install.ps1`, no administrator rights used. Verified by compiling the
  preserved `SAV.Core` project: **Build succeeded, 0 warnings, 0 errors.**
  `Microsoft.WindowsDesktop.App 10.0.15` is present, so WPF is available.
- **Live switch approval** — granted, and the test is done.

Next step is the application itself, built on the adapter proven here.
