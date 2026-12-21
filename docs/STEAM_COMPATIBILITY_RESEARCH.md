# Steam Compatibility Research

> **Historical record, 2026-12-06.** Kept as it was written; later work changed some of
> what it says. For the current state see `KNOWN_LIMITATIONS.md` and
> `REAL_TEST_RESULTS.md`.

Date: 2026-12-06
Observed client: Steam bootstrapper 11.23.65.88, **client build 1794536281**
Host: Windows 11 Pro 10.0.26300

Primary sources: the live Steam installation on this machine, Steam's own logs,
and the current source of the reference projects. Identifiers are masked.

---

## 1. Where Steam keeps what

| Path / key | Contents | Sensitive? | SAV |
|---|---|---|---|
| `HKLM\SOFTWARE\WOW6432Node\Valve\Steam` → `InstallPath` | install directory | no | read |
| `HKCU\Software\Valve\Steam` → `SteamPath`, `SteamExe` | paths | no | read |
| `HKCU\Software\Valve\Steam` → `AutoLoginUser` | account **name** to sign in as | no | **write** |
| `HKCU\Software\Valve\Steam` → `RememberPassword` | DWORD flag | no | **write** |
| `HKCU\Software\Valve\Steam` → `RunningAppID` | AppID of running game, 0 if none | no | read (preflight) |
| `HKCU\Software\Valve\Steam\ActiveProcess` → `ActiveUser` | **32-bit AccountID signed in now**, 0 at login prompt | no | read (verification) |
| `HKCU\Software\Valve\Steam\ActiveProcess` → `pid` | client PID | no | read |
| `config\loginusers.vdf` | remembered accounts + flags. **No tokens.** | no | **write (marker only)** |
| `config\config.vdf` | `Accounts` name→SteamID map, depot keys, settings | mixed | **read only** |
| `%LOCALAPPDATA%\Steam\local.vdf` → `ConnectCache` | **refresh-token blobs** | **YES** | **count keys only** |
| `ssfn*` | machine-auth material | **YES** | **never** |
| `userdata\<AccountID>\` | per-account local settings | no | read (existence) |
| `logs\connection_log.txt` | logon results | no | read (diagnostics) |
| `logs\bootstrap_log.txt` | **real client build**, verification events | no | read |

### Identity arithmetic

```
SteamID64 = AccountID + 76561197960265728
```

`ActiveUser` and `userdata` folders use the 32-bit **AccountID**;
`loginusers.vdf` keys and `config.vdf` `SteamID` use **SteamID64**. Comparing
across the two spaces without converting produces false "orphan" results — a
mistake I made and corrected during this research.

### Determining the real client build

`steam.exe`'s file version (11.23.65.88, dated 2026-11-13) is only the
**bootstrapper**. The actual client build comes from `bootstrap_log.txt`:

```
Download skipped: /steam_client_win64 version 1794536281, installed version 1794536281
```

Compatibility checks must use **1794536281**, not the .exe version. SAV reads it
accordingly.

---

## 2. `loginusers.vdf` — two schemas, both Valve's

The live file on this machine (client 1794536281) contains, per account:

```
AccountName, PersonaName, RememberPassword,
WantsOfflineMode, SkipOfflineModeWarning, AutoLogin, timestamp
```

A leftover `loginusers.vdf_temp` on the same machine uses different keys:

```
AccountName, PersonaName, RememberPassword,
WantsOfflineMode, SkipOfflineModeWarning, MostRecent, AllowAutoLogin, Timestamp
```

| | current | legacy |
|---|---|---|
| active marker | `AutoLogin` | `MostRecent` |
| auto-login permission | *(absent)* | `AllowAutoLogin` |
| time key casing | `timestamp` | `Timestamp` |

**Both are written by Steam itself.** `bootstrap_log.txt` records
`Verification complete` at exactly `2026-12-05 13:33:06` — the precise mtime of
the `_temp` file. I initially attributed the legacy schema to a third-party tool;
that was wrong.

**Implication for SAV.** Key names and casing are not stable across Steam code
paths, so SAV:
- matches keys **case-insensitively** on read;
- maintains `MostRecent` **only if Steam already wrote it**, and never invents it;
- preserves unknown and future keys byte-for-byte (tested);
- refuses to write at all if parse→serialize is not byte-identical.

---

## 3. Authentication behaviour, from nine months of real logs

`logs/connection_log.txt`, 2026-03-14 → 2026-12-06:

| Logon response | Count |
|---|---|
| `OK` | 498 |
| `Access Denied` | 2 |

- **Zero** `AccountLoginDenied`, `NeedTwoFactor`, or Steam Guard challenges.
- Six distinct accounts logged on successfully (481 / 6 / 4 / 4 / 2 / 1 times).
- Switching between remembered accounts does not normally re-prompt.

The two failures, on one account, minutes apart:

```
[2026-12-02 18:24:56] RecvMsgClientLogOnResponse() : [I:0:0] 'Access Denied'
[2026-12-02 18:24:56] Clearing in-memory token - 15 (Access Denied): LogonFailureReceived(2)
```

The same account then logged on `OK` at 18:28:03 after re-authentication.

**Conclusion.** Refresh tokens are long-lived but can be rejected and cleared
without warning. "Remembered" ≠ "valid session". SAV must never show `Ready`
unless it can verify, and must handle `AuthenticationRequired` as a normal
outcome rather than an error.

### Session capacity, measured

| Measure | Count |
|---|---|
| `loginusers.vdf` entries | 6 |
| `ConnectCache` session records | **7** |
| `userdata` folders | 7 |
| distinct accounts with successful logons in logs | 6 |

Steam retained **7** session records. **No six-account limit was found.** The
`ConnectCache` keys are opaque, so this is a count, not per-account attribution.
The conclusive evidence is the logon history: only **4** distinct accounts had
ever logged on before 2026-12-02, and the sixth account's first logon (2026-12-04)
**succeeded**. See `ROOT_CAUSE_ANALYSIS.md` §3.4. The
one account with a `ConnectCache` record and a `userdata` folder but no
`loginusers.vdf` entry appears exactly once in the logs —
`CCMInterface::SetSteamID` on 2026-12-02 18:44:25 with **no logon response** — so
it never completed a sign-in.

Valve documents no maximum, and absence of documentation proves nothing either
way. SAV therefore reports what it observes and promises no retention guarantee.

---

## 4. Reference projects

### TcNo Account Switcher — GPLv3

Current source, `internal/steam/` (the older
`TcNo-Acc-Switcher-Server/Data/Platform/SteamSwitcherFuncs.cs` is gone — the
project was rewritten in Go).

**Writes to `loginusers.vdf`:** `AccountName`, `PersonaName`, `Timestamp`,
`WantsOfflineMode`, `MostRecent`, `AutoLogin`, `RememberPassword`
(`SkipOfflineModeWarning` when non-empty). It sets **both** `MostRecent` and
`AutoLogin` to `1` on the target and `0` elsewhere. Its own comments state
"AutoLogin is the active-session marker in current Steam loginusers.vdf files"
and "MostRecent is ... legacy". It emits capital-`Timestamp` but never sets it.

**Registry:** `AutoLoginUser` (string, the target's AccountName) and
`RememberPassword` (DWORD 1) under `HKCU\Software\Valve\Steam`. Same mechanism
SAV uses — this independently corroborates it.

**Authentication material:** no `ssfn*`, `ConnectCache` or `local.vdf` handling in
the switch path. However it **rewrites `config/config.vdf` on every switch** to
toggle `AlwaysShowUserChooser`, and it backs up `loginusers.vdf` to
`loginusers.vdf_last`. Its optional "Steam Guard vault" stores authenticator
secrets — a feature SAV will not have.

**Shutdown:** terminates `steam.exe`, `steamwebhelper.exe`, `GameOverlayUI.exe`
and the `Steam Client Service` by name, via a user-configurable closing method.

**Verification:** **none.** The terminal result is literally
`launch_requested_login_unverified`. The only check is a pre-switch
already-active short-circuit.

**Open defect — issue #539**, "Steam does not launch after account switch":
> "Steam icon appears briefly in the taskbar before vanishing."

Opened 2026-08-16 (Windows 11, v4.0.7). Owner commented 2026-11-16
"This should be fixed and improved" pointing at v4.0.9; a reporter confirmed on
2026-11-28 that v4.0.9 has the same problem. **Still open.** Reporters note a
manual relaunch afterwards shows the switch did work, and that the failure is
inconsistent. **No mention of any account-count limit.**

*Decision:* GPLv3 is incompatible with shipping SAV under a permissive licence,
so **no TcNo code is copied**. Its mechanism is corroborating evidence only. SAV
differs deliberately in three ways: graceful `-shutdown` instead of kill,
mandatory post-launch verification, and never writing `config.vdf`.

### Steam Account Manager (RequiDev)

**Attribution note:** this characterisation is carried over from the previous
attempt's own `SAV-phase1/docs/STEAM_RESEARCH.md`, which recorded that the
project "stores encrypted authentication material belonging to Steam" and that no
licence was evident at the repository root at its review time. **I did not review
this project's source myself**, so unlike the TcNo findings above it is
second-hand and should be re-verified before being relied on.

Storing and replaying credentials — encrypted or not — is squarely inside SAV's
prohibited set.

*Decision:* not used as a model, and no code reused. Re-verify if it ever matters.

---

## 5. Design decisions, with the evidence behind each

| Decision | Evidence |
|---|---|
| Switch via `AutoLoginUser` + `AutoLogin` marker | Live registry/VDF/`ActiveUser` agreement; independently corroborated by TcNo |
| Verify with `ActiveProcess\ActiveUser` | Matched the active account exactly on a live session |
| `steam.exe -shutdown`, wait for exit, settle, relaunch | TcNo #539 is the kill-and-relaunch failure mode |
| Never write `config.vdf` | TcNo rewrites it; unnecessary for switching |
| Never read `ConnectCache` values | They are refresh tokens |
| Case-insensitive key matching; preserve unknown keys | Two Valve schemas coexist on one machine |
| Byte-identical round-trip gate before any write | Protects against unmodelled future schemas |
| Refuse to switch when `RunningAppID != 0` | Never interrupt a running game |
| Report `AuthenticationRequired`, never fake success | The `Access Denied` / token-clearing events are real |
| Read client build from `bootstrap_log.txt` | `steam.exe` file version is only the bootstrapper |
| No promise of unlimited remembered sessions | Retention is Valve's behaviour and can change |

---

## 6. Fragility, and how SAV detects Steam changing underneath it

Everything here is **observed behaviour of a specific build (1794536281)**, not a
documented contract. Valve can change it in any update. Mitigations:

1. Record the client build; flag when it changes since the last successful switch.
2. The round-trip gate fails closed on an unfamiliar file format.
3. The diff guard fails closed on an unexpected mutation.
4. Verification failure surfaces as `Unverified`, never as success.
5. The Steam adapter sits behind an interface so it can be replaced without
   touching the UI or database.
