# Root Cause Analysis — why the previous Steam Account Vault attempt did not switch accounts

> **Historical record, 2026-12-06.** Kept as it was written; later work changed some of
> what it says. For the current state see `KNOWN_LIMITATIONS.md` and
> `REAL_TEST_RESULTS.md`.

Date: 2026-12-06
Machine: Windows 11 Pro 10.0.26300
Steam bootstrapper 11.23.65.88 · Steam client build 1794536281
Investigator: Claude (Opus 5), working from the preserved trees `SAV-phase1/` and `SAV-beta/`

All Steam account identifiers in this document are masked. Full identifiers were
never copied into the repository, and were never sent to any external service.

---

## 0. Correction, 2026-12-06 (later the same day)

**This document originally described the previous attempt using only the two
directories in `D:\SteamAccountVault`. That was incomplete.** A later check of
Windows' notification-icon registry revealed a substantially larger body of
prior work elsewhere on this machine:

| Location | What it is |
|---|---|
| `D:\SteamAccountVault\SAV-phase1`, `SAV-beta` | the trees named in the brief (2026-12-03) |
| `~\SAV-source-1796310159170` | source snapshot (2026-12-03) |
| `~\SAV-030-QA-…`, `~\SAV-040-QA-…`, `~\SAV-051-WinQA-…` | QA runs with portable zips (2026-12-04) |
| `~\AppData\Local\Programs\SteamAccountVault\{0.4.0, 0.5.0, 0.5.1}` | **three installed builds**, with an uninstaller |

So versions 0.3.0 through 0.5.1 were built, packaged and installed — far more
than the two folders suggested. **The file count in §2.1 below described only
`D:\SteamAccountVault`; across all prior work there are 85 source files.**

**The central conclusion is unchanged, and is now much better supported.**
Re-running the same search across all 85 files:

```
AutoLoginUser  -> 0      ConnectCache  -> 0      Registry      -> 0
loginusers     -> 0      ssfn          -> 0      steam.exe     -> 0
ActiveProcess  -> 0      ActiveUser    -> 0      RunningAppID  -> 0
```

The **only** Steam interaction anywhere in the entire prior codebase is the URI
`steam://open/main`, appearing 8 times. Its implementation,
`SAV.Core/SteamClientHandoff.cs` in 0.5.1, is six lines long and carries the
comment *"This opens the client only."* It launches Steam. It cannot select an
account, and nothing calls it with one.

Version 0.5.1's `SwitchCoordinator` is the **same fixture design** as 0.3.0's,
down to the comment *"Fixture contract only. No production adapter is included
or implied by this interface."* Across five releases the Steam engine never
advanced past `FixtureAccount(int Key)`.

Its own shipped `TEST_RESULTS.txt` states the position plainly:

> "Unit and integration checks used synthetic fixtures. The Windows GUI and
> installer execution remain unverified."

…above 63 passing tests, including `fixture_capacity_10000` and
`1000_sequential_simulated_switches`.

### What that line did achieve, and did well

It would be unfair to call it wasted. Versions 0.3.0–0.5.1 built a genuinely
careful account catalog, a storage layer with optimistic-concurrency revisions,
rotating backups, explicit recovery with preview, a writer lock and
reparse-point rejection, a preferences store, an Arabic interface and a working
installer. Several of those ideas are better than my first pass and are recorded
in `DECISIONS.md` as things to adopt.

**What it never had was the one feature the product exists for.** Five releases
were packaged and installed without a single line of code that could switch a
Steam account — which is exactly why the user experienced it as not working.

---

## 1. Summary

**The previous attempt did not fail at Steam integration. It never implemented Steam integration.**

There was no defect in a switching mechanism, because no switching mechanism
existed. The prior code contains a complete, well-tested state machine that
operates on synthetic integers, plus a user interface action that tells the user
to go and switch accounts manually in Steam. The two were never connected to
Steam, and the code says so explicitly in its own comments.

This is a scoping and reporting failure, not a technical one. It matters because
the project documents reported progress ("28 passed, 0 failed") against a mock,
while the single feature the product exists for was deferred.

A second, independent blocker: **no .NET SDK is installed on this machine**, so
none of the prior code can currently be rebuilt at all.

---

## 2. Evidence

### 2.1 The switch engine operates on synthetic integers, by design

`SAV-phase1/src/SAV.Core/SwitchCoordinator.cs` is the whole engine. Its target
type is an integer wrapper:

```csharp
public readonly record struct FixtureAccount(int Key)
{
    public bool IsValid => Key > 0;
}
```

Its only collaborator is an interface whose name and comment state the scope:

```csharp
// Fixture contract only. No production adapter is included or implied by this interface.
public interface ISimulatedSteamAdapter
```

Every method is simulated: `InspectAsync`, `HasFixtureAsync`,
`SimulatePickerAsync`, `ObserveFixtureAsync`.

The decisive measurement. The two trees in `D:\SteamAccountVault` contain **15**
source files (`*.cs`, `*.ps1`, `*.xaml`), excluding `bin/`, `obj/` and `.git/`.
(See §0: across *all* prior work on this machine there are **85**, and the result
below is identical for all of them.) Searching every indicator that Steam
integration would require:

```
pattern 'Registry'       -> 0 source file(s)
pattern 'loginusers'     -> 0 source file(s)
pattern 'Process\.Start'  -> 0 source file(s)
pattern 'steam\.exe'      -> 0 source file(s)
pattern 'ActiveUser'     -> 0 source file(s)
pattern 'AutoLoginUser'  -> 0 source file(s)
pattern 'SteamID'        -> 0 source file(s)
pattern 'Valve'          -> 0 source file(s)
```

**Zero hits for all eight**, across every source file in both trees, including
`SAV-beta/Core.Tests`, `SAV-beta/Packaging` and `SAV-beta/QA` — and, as §0
records, across all 85 source files of every prior version up to 0.5.1. The word
"Valve" does not appear in any of it. There is no code that could talk to Steam.

### 2.2 The only user-facing "switch" action is a message box

`SAV-beta/Desktop/TrayMenu.cs`, the tray item labelled "Change account in Steam",
does this and nothing else:

```csharp
MessageBox.Show(window, ar
    ? "افتح Steam بنفسك واختر تغيير الحساب من قائمة Steam..."
    : "Open Steam yourself and choose Change Account in the Steam menu...",
```

The product's core action was a instruction to do it by hand.

### 2.3 The desktop application could not have run

- `SAV-beta/Desktop/` contains `App.xaml`, `Desktop.csproj` and `TrayMenu.cs`.
- There is **no `App.xaml.cs`**, **no `MainWindow`**, and no entry point.
- `App.xaml` declares `ShutdownMode="OnMainWindowClose"` for a main window that
  does not exist.
- `SAV-beta/SteamAccountVault.slnx` references only
  `Phase1/src/SAV.Core` and `Phase1/tests/SAV.SelfTests`. **`Desktop.csproj` is
  not in the solution at all.**
- `git status` in `SAV-beta/` shows `Core/`, `Desktop/`, `Packaging/`, `QA/` and
  `docs/` as *untracked*. Only the `Phase1/` mock was ever committed.

So the GUI was never built, never run, and never version-controlled.

### 2.4 The prior documents state the omission plainly

`SAV-phase1/PROJECT_STATUS.md`:
> "تكامل Steam الحقيقي وواجهة المستخدم وإصدار المنتج 1.0 خارج نطاق هذه المرحلة"
> (Real Steam integration, the user interface, and the 1.0 release are outside the scope of this phase.)

`SAV-phase1/TEST_RESULTS.md`:
> `Self-tests: 28 passed, 0 failed (synthetic fixtures only).`
> "كل النتائج تخص محوّل المحاكاة في الذاكرة" (All results concern the in-memory simulation adapter.)

`SAV-phase1/docs/STEAM_RESEARCH.md` recorded the decision to defer the feature:
> "بضغطة واحدة مؤجل" (One-click [switching] deferred.)

The prior work was honest in its own documents about being a mock. The failure is
that a mock was delivered as progress toward a product whose entire purpose is the
part that was skipped.

### 2.5 No .NET SDK is installed

```
dotnet --list-sdks      -> (empty)
dotnet --list-runtimes  -> Microsoft.NETCore.App 3.1.8 / 8.0.19 / 9.0.23 / 10.0.9
                           Microsoft.WindowsDesktop.App 3.1.8 / 9.0.23 / 10.0.9
```

Runtimes only. `SAV-phase1/TEST_RESULTS.md` says SDK 10.0.404 was used
"مؤقتًا" (temporarily) — it was acquired for that session and is gone. The
compiled DLLs in `bin/Release/net10.0/` are leftovers that cannot be reproduced
until an SDK is installed.

---

## 3. The reported "sixth account" failure with TcNo Account Switcher

The brief asked specifically about a failure when switching to a sixth account.
**No evidence of any account-count limit was found. Three independent lines of
evidence contradict it.**

### 3.1 Steam's own session store holds more than six

`%LOCALAPPDATA%\Steam\local.vdf` contains a `ConnectCache` section with
**7 session records** on this machine, while `loginusers.vdf` lists **6
accounts**. Record values were never read — only the key count.

Seven distinct accounts have been used on this machine (7 `userdata` folders),
so the store tracked all seven. **No six-account ceiling was found.** Stated that
way deliberately: the `ConnectCache` keys are opaque, so 7 records against 7
accounts is strong but not per-account attribution. The decisive evidence is
§3.4 below.

### 3.2 Steam's connection log shows no authentication failure on any switch

`logs/connection_log.txt` covers 2026-03-14 to 2026-12-06. Every logon response
in the whole file:

| Result | Count |
|---|---|
| `OK` | 498 |
| `Access Denied` | 2 |

Six distinct accounts logged on successfully (481, 6, 4, 4, 2 and 1 times).
There is **not one** `AccountLoginDenied`, `NeedTwoFactor`, or Steam Guard
challenge in nine months of logs. Switching between remembered accounts does not
normally re-prompt.

The two `Access Denied` events (2026-12-02 18:24:56 and 18:26:59, one account)
are the genuine failure mode, and it is not about counting:

```
RecvMsgClientLogOnResponse() : [I:0:0] 'Access Denied'
Clearing in-memory token - 15 (Access Denied): LogonFailureReceived(2)
```

A stored refresh token was rejected, Steam cleared it, and the same account
logged on `OK` at 18:28:03 after re-authentication. **A remembered account is not
the same as a currently valid session.** That distinction drives the SAV account
status model.

### 3.3 TcNo's actual defect is an unverified launch, not a limit

From TcNo Account Switcher's current source (`internal/steam/`, GPLv3):

- Its switch writes `loginusers.vdf` (`AccountName`, `PersonaName`, `Timestamp`,
  `WantsOfflineMode`, `MostRecent`, `AutoLogin`, `RememberPassword`) and sets
  `HKCU\Software\Valve\Steam` → `AutoLoginUser` (string) and
  `RememberPassword` (DWORD 1).
- It terminates `steam.exe`, `steamwebhelper.exe`, `GameOverlayUI.exe` and the
  `Steam Client Service` by name.
- **It performs no verification after launch.** Its terminal result is literally
  `launch_requested_login_unverified`.
- It also rewrites `config/config.vdf` on every switch (to toggle
  `AlwaysShowUserChooser`).

TcNo issue #539, "Steam does not launch after account switch", reports:
> "Steam icon appears briefly in the taskbar before vanishing."

Opened 2026-08-16 on Windows 11, still **open** as of 2026-11-28 with a reporter
confirming it persists in version 4.0.9. The owner's 2026-11-16 comment,
"This should be fixed and improved", did not resolve it. Issue #539 contains **no
mention of any account-count limit or sixth-account failure.**

### 3.4 A six-account cap is ruled out by the logon history

Counting first-ever successful logons per account from `connection_log.txt`:

| account | first `OK` logon | total `OK` |
|---|---|---|
| acct-G | 2026-03-28 | 481 |
| acct-L | 2026-09-19 | 6 |
| acct-K | 2026-09-19 | 4 |
| acct-I | 2026-11-14 | 4 |
| acct-J | 2026-12-02 | 2 |
| acct-H | 2026-12-04 | 1 |

**Only 4 distinct accounts had ever logged on before 2026-12-02.** The fifth
first logged on during that day, and the sixth on 2026-12-04 — and **it
succeeded** (`OK`). At the time of the reported trouble there was no sixth
account to fail on, and when a sixth one did arrive it worked.

### 3.5 What the 2026-12-02 logs actually show

The unfiltered 18:20–18:50 window on 2026-12-02 — the day before the previous
attempt — tells a different story from an account limit:

1. **Sustained network failure.** Repeated
   `RecvMsgClientLogOnResponse() : 'Try another CM' / 'Failure'` with
   `StartAutoReconnect()` backing off 10s → 23s → 53s.
2. **Two `Access Denied` rejections** on one account (18:24:56 and 18:26:59),
   each immediately followed by `Clearing in-memory token`, interleaved with that
   network churn. The same account logged on `OK` at 18:28:03.
3. **A switch that silently did nothing.** At 18:44:25:

   ```
   [Connected, 0, 7] [ORPHAN] CCMInterface::SetSteamID( [ORPHAN] )
   ```

   This is the account-selection step for the seventh account — and **no
   `LogOn()` and no `LogOnResponse` follow it anywhere**. The session simply
   ended. That account has a `userdata` folder and a `ConnectCache` record but
   has never completed a single sign-in, and it is the one account missing from
   `loginusers.vdf`.

Item 3 is the reported symptom, captured in Steam's own log: a switch was
initiated, Steam set the target identity, and no sign-in ever happened. A tool
that does not verify would report that as success.

**Assessment.** The symptom — a switch that appears to do nothing — matches TcNo
#539 plus an account that had no valid session, during a period of network
instability. It was not an account-count limit: the data above rules that out.
Whether the specific trigger was #539's kill-and-relaunch race or the failed
session cannot be settled from these logs alone; both are consistent with what is
recorded, and both are handled by SAV's verification step, which refuses to call
an unverified launch a success.

**Confirmed by the user (2026-12-06):** the tool in use on 2026-12-02 was **TcNo
Account Switcher**. That removes the main alternative explanation and makes issue
#539 the leading diagnosis: TcNo killed Steam, rewrote the files, relaunched
immediately, and — having no verification step — would have reported success
whatever happened next. Steam's log shows what actually happened: the identity
was set and no sign-in followed.

This is now a well-supported diagnosis rather than a guess. It still falls short
of proof, which would need #539 reproduced under instrumentation. What matters
for SAV is that both candidate causes are handled: graceful shutdown addresses
the race, and mandatory verification means SAV could not have reported that
2026-12-02 attempt as a success.

### 3.6 One hypothesis I tested and rejected

I initially suspected a **schema mismatch**: the current Steam client writes
`AutoLogin` and lowercase `timestamp`, while a stale `loginusers.vdf_temp` on
this machine (171 bytes larger) used the older `MostRecent`, `AllowAutoLogin` and
capital-`Timestamp` keys. The theory was that third-party tools write keys the
current client ignores.

**Rejected, on two counts:**

1. `logs/bootstrap_log.txt` records `Verification complete` at exactly
   `2026-12-05 13:33:06` — the precise mtime of `loginusers.vdf_temp`. **Steam
   itself wrote that file**, during its own startup verification. Both schemas
   are Steam's own.
2. TcNo writes **both** markers, and its own source comments say
   "AutoLogin is the active-session marker in current Steam loginusers.vdf files"
   and "MostRecent is ... legacy". It is not writing the wrong key.

Recording this because it was a plausible theory that the evidence killed, and
the brief asked for root causes rather than narratives.

---

## 4. What the previous attempt got right, and is worth keeping

- The **state machine shape** in `SwitchCoordinator.cs` is sound: single-operation
  locking via `Interlocked.CompareExchange`, linked cancellation plus a timeout
  budget, and an outcome enum that already distinguishes `Inconclusive`,
  `ReauthenticationRequired` and `IdentityMismatch` from `Switched`. Carried
  forward.
- Its refusal to report success without identity verification is exactly right,
  and is the thing TcNo lacks.
- `VaultStore.cs` has genuinely careful input validation: Unicode
  normalisation for duplicate detection, bidirectional-override character
  rejection, UNC/remote path refusal, atomic export via temp-file-then-move.
  Worth keeping.
- The security posture in its docs (never store passwords, never touch tokens) is
  the right posture and is retained in full.

What must change is that the adapter has to talk to Steam, and the result has to
be verified against Steam.

---

## 5. Corrective actions taken

| Root cause | Action |
|---|---|
| No Steam integration existed | Built a working adapter against the real client. See `FEASIBILITY_REPORT.md`. |
| Success reported without verification | `ActiveUser` identity check is mandatory; outcomes are `Completed` / `AuthenticationRequired` / `IdentityMismatch` / `Unverified`. Never "success" by default. |
| Hard-kill relaunch race (TcNo #539) | `steam.exe -shutdown` only, wait for process exit, then settle before relaunch. Never `taskkill`. |
| Blind file rewrite | Parse → serialize round-trip must be byte-identical before any write, plus a diff guard asserting only marker lines changed. |
| `config.vdf` rewritten by TcNo | SAV never writes `config.vdf`. It is read for the account-name map only. |
| Progress reported from mocks | Simulated and real results are kept in separate documents and never totalled together; `FEASIBILITY_REPORT.md` §1 states the verified count as 4 of 9 rather than rounding up. |
| Verification could trust stale state | A reading counts only once a live `steam.exe` with a new pid exists, and needs several consecutive identical readings. Unit-tested with injected probes. |
| Mutation computed from a stale read | `loginusers.vdf` is re-read and re-gated **after** Steam exits, because Steam rewrites it around logon and shutdown. |
| Masking leaked information | The first masker returned `w****1`, disclosing length and first/last character, and **collided between two different accounts on this machine**. Replaced with opaque `acct-XXXX` labels. |
| No .NET SDK | Flagged to the user; the feasibility gate was built in PowerShell so it needs no SDK. |

---

## 6. Preserved prior work

`SAV-phase1/` and `SAV-beta/` are untouched. New work is in the sibling
directory `SAV/` with its own git repository. Nothing was deleted.
