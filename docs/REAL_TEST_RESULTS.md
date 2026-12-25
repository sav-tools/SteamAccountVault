# Real Steam Test Results

**These are results against the real Steam client with real accounts.** They are
recorded separately from the simulated suite in `FEASIBILITY_REPORT.md` §5 and
are never added to those totals.

> **How to read this.** The rounds are in the order they were run, each kept as
> it was written at the time. Early rounds say that offline accounts cannot be
> verified, and list items as not yet tested; later rounds changed both. The
> newest results, for 1.0.3, are at the end. For the current state see
> `KNOWN_LIMITATIONS.md`.

Date: 2026-12-06, 20:09–20:10 local
Host: Windows 11 Pro 10.0.26300
Steam bootstrapper 11.23.65.88 · client build 1794536281
Authorised by: the user, who was present throughout
Accounts: two of their own remembered accounts, referred to as `acct-A` and `acct-B`

---

## Test A — registry-only switch, `acct-A` → `acct-B`

Command:

```powershell
Invoke-SavSwitch -TargetAccountName <acct-ec4f> -RegistryOnly -Execute
```

(The parameter was `-RegistryOnly` at the time of the test; it is now the
default, and the opt-in for writing the file is `-WriteLoginUsersMarker`. The
behaviour tested is what SAV now does by default.)

Result:

```
OUTCOME        : Completed
VerifiedActive : True
Mode           : registry-only
Reason         : Target account verified active.
```

Timeline:

| time | step |
|---|---|
| 20:09:15 | preflight passed (`RunningAppID = 0`) |
| 20:09:15 | saved previous `AutoLoginUser` |
| 20:09:15 | `steam.exe -shutdown` issued |
| 20:09:19 | steam.exe **and all 7 webhelpers** gone after **4.7 s** |
| 20:09:19 | `AutoLoginUser` + `RememberPassword` set; **loginusers.vdf not opened** |
| 20:09:19 | `steam.exe` relaunched |
| 20:09:27 | **verified `Completed` after 7.2 s** |

**Total elapsed: about 12 seconds.**

Observation trail, which is the evidence for capabilities 5, 7 and 8. The
`acct=` column held raw 32-bit AccountIDs in the tool's output; they are shown
here as the corresponding last-4 SteamID64 handles:

```
t=0      acct=0           pid=0       running=True  fresh=False
t=1.1    acct=0           pid=1732    running=True  fresh=True
t=2.1    acct=0           pid=1732    running=True  fresh=True
t=3.1    acct=0           pid=1732    running=True  fresh=True
t=4.1    acct=0           pid=1732    running=True  fresh=True
t=5.2    acct=acct-B      pid=1732    running=True  fresh=True
t=6.2    acct=acct-B      pid=1732    running=True  fresh=True
t=7.2    acct=acct-B      pid=1732    running=True  fresh=True
```

## Test A2 — registry-only switch back, `acct-B` → `acct-A`

```
OUTCOME        : Completed
VerifiedActive : True
```

Steam exited in 4.7 s (previous pid 1732); verified `Completed` after 5.1 s.

```
t=0      acct=0           pid=0       fresh=False
t=1      acct=0           pid=23540   fresh=True
t=2.1    acct=0           pid=23540   fresh=True
t=3.1    acct=acct-A     pid=23540   fresh=True
t=4.1    acct=acct-A     pid=23540   fresh=True
t=5.1    acct=acct-A     pid=23540   fresh=True
```

The machine was left on the account it started on.

---

## What these two runs establish

### 1. The mechanism works, and no credential was ever involved

Steam's own log for both switches:

```
[2026-12-06 20:09:24] [acct acct-B]  RecvMsgClientLogOnResponse() : 'OK'
[2026-12-06 20:10:07] [acct acct-A] RecvMsgClientLogOnResponse() : 'OK'
```

Plain `'OK'` both times. **No Steam Guard challenge, no password prompt, no
token rejection.** Steam used its own remembered session, which is exactly the
intended workflow. SAV set a username string in the registry and started Steam;
it never saw or needed a secret.

### 2. SAV does not need to write `loginusers.vdf` at all — a safety win

This is the most consequential finding, and it was not anticipated.

Before Test A, `loginusers.vdf` had mtime 18:29:51 and `AutoLogin=1` on
`acct-A`. After a **registry-only** switch in which SAV never opened the file:

```
acct-B  autoLogin=1   lastSeen 2026-12-06 20:09:25
acct-A  autoLogin=0   lastSeen 2026-12-06 18:29:51
```

mtime had moved to 20:09:25. **Steam itself rewrote the file**, moving the
`AutoLogin` marker to the new account. Setting `AutoLoginUser` in the registry is
sufficient; Steam does the rest.

Consequently **registry-only is now SAV's default**, and the entire
file-corruption risk class — parsing, re-serializing and replacing a Steam
config file — is simply not on the normal path. The round-trip gate, diff guard,
backup and atomic replace remain implemented and tested, behind
`-WriteLoginUsersMarker`, in case a future client needs them.

### 3. The stale-state guards were necessary, not defensive padding

Both trails show two hazards occurring in reality:

- **At `t=0`, `pid=0`** while `ActiveProcess` had not yet been repopulated. A
  verifier that trusted its first reading would have read stale state. The
  `fresh=False` guard rejected it.
- **`acct=0` persisted for 4.1 s in Test A and 2.1 s in Test A2** — a normal
  part of Steam starting up. A verifier that treated `ActiveUser==0` as
  "authentication required" would have reported a false failure on **both**
  runs. The dwell requirement prevented that.

Had the first version of this verifier shipped — first-poll, no pid check, zero
means auth-required — it would have mis-reported both of these successful
switches.

### 4. Graceful shutdown is fast

`steam.exe -shutdown` cleared steam.exe and all 7 `steamwebhelper.exe` processes
in **4.7 s on both runs**. There is no performance argument for killing
processes, which is what TcNo does and what its open issue #539 is about.

---

## Capability status after these runs

| # | Capability | Status |
|---|---|---|
| 1 | Detect the installed Steam client | **Verified live** |
| 2 | Detect whether Steam is running | **Verified live** |
| 3 | Identify the active account | **Verified live** |
| 4 | Discover remembered accounts | **Verified live** |
| 5 | Detect that Steam requires new authentication | **Still not observed** — no prompt occurred, because both sessions were valid. The `ActiveUser==0` startup phase was observed and correctly *not* treated as a prompt |
| 6 | Initiate the supported switching workflow | **Verified live, both directions** |
| 7 | Start Steam normally | **Verified live** |
| 8 | Detect whether the requested account became active | **Verified live, both directions** |
| 9 | Fail without corrupting Steam or user data | **Partly** — nothing was corrupted across two runs, but no failure was deliberately induced |

**7 of 9 verified against real Steam.** Two remain: the authentication-required
state, which needs an account whose session has actually expired, and induced
failure handling.

---

## Not yet tested

- More than two accounts in sequence (the 6 → 8 → 10 progression).
- Retention across a Windows restart.
- An account with `WantsOfflineMode=1` (`acct-C` carries this flag; whether
  `ActiveUser` is even populated when Steam starts offline is unknown).
- Switching while Steam is mid-update.
- A deliberately induced failure, to exercise the restore path against real files.
- Whether repeated switching over days eventually triggers re-authentication.

## Honest limits of this evidence

Two successful switches on one machine, one Steam build, two accounts, with both
sessions valid and the network healthy. That is enough to prove the mechanism is
real and to justify building on it. It is **not** enough to promise reliability
across machines, builds, account counts or network conditions, and it says
nothing about how long Valve will keep this behaviour.

---

# Round 2 — all six accounts, and the offline-mode defect it exposed

Same session, 2026-12-06 20:14–20:30, same authorisation.

## The 12-switch cycle

`Run-LiveCycle.ps1` visited every remembered account, then alternated
first↔last three times, then returned to the origin.

| phase | account | offline flag | outcome | verified | sec | ActiveUser seen |
|---|---|---|---|---|---|---|
| all-accounts | acct-B | no | Completed | **yes** | 9.3 | yes |
| all-accounts | acct-C | **yes** | AuthenticationRequired | no | 31.4 | **NEVER** |
| all-accounts | acct-D | **yes** | AuthenticationRequired | no | 31.4 | **NEVER** |
| all-accounts | acct-E | no | Completed | **yes** | 9.9 | yes |
| all-accounts | acct-F | **yes** | AuthenticationRequired | no | 31.4 | **NEVER** |
| alt-1-first | acct-A | no | Completed | **yes** | 9.2 | yes |
| alt-1-last | acct-F | **yes** | AuthenticationRequired | no | 34.9 | **NEVER** |
| alt-2-first | acct-A | no | Completed | **yes** | 9.9 | yes |
| alt-2-last | acct-F | **yes** | AuthenticationRequired | no | 34.9 | **NEVER** |
| alt-3-first | acct-A | no | Completed | **yes** | 9.9 | yes |
| alt-3-last | acct-F | **yes** | AuthenticationRequired | no | 34.9 | **NEVER** |
| return-to-origin | acct-A | no | Completed | **yes** | 9.9 | yes |

**Online accounts: 6 of 6 verified, every one between 9.2 s and 9.9 s.** That is
the repeatability evidence, including three first↔last alternations.

**Offline-flagged accounts: 0 of 6 verified**, each reporting
`AuthenticationRequired` after `ActiveUser` read 0 across **26 consecutive
polls**. Had the cycle not been run, this would have shipped.

## What was actually happening

A single controlled switch to `acct-F` with every non-`ActiveUser` signal
inspected:

| signal | value |
|---|---|
| registry `AutoLoginUser` | the target (`acct-d664`) — SAV set it |
| `loginusers.vdf` `AutoLogin=1` | **on the target** — Steam moved it itself |
| `ActiveProcess\pid` | 18688, a live steam.exe |
| `ActiveProcess\ActiveUser` | **0** |
| Steam log | `SetSteamID(acct-F)` followed by **`LogOff()`** |

So the switch **worked** — Steam selected the account — but Steam never signed
in, because `WantsOfflineMode=1` means the account starts offline and never
contacts a CM. **`ActiveUser` is therefore not a valid verification signal for
offline-mode accounts**, and `AuthenticationRequired` was a false and misleading
label: Steam was not asking for anything.

Three of the six accounts on this machine carry that flag.

## The fix

1. `Get-SavSteamSelectedAccount` reads the `AutoLogin` marker Steam maintains
   itself. It works offline, and is honest about being weaker evidence: it proves
   Steam *selected* an account, not that a session is live.
2. Preflight detects `WantsOfflineMode=1` on the target and shortens the dwell.
3. A new outcome, **`SwitchedNotSignedIn`**, with `VerifiedActive = False`. This
   follows the brief's rule: *if verification is unavailable, report an
   unverified result rather than a successful switch.*
4. The secondary signal is consulted **only** for `OfflineNoSession` and
   `Unverified`. It can never upgrade a genuine `AuthenticationRequired`.

Re-tested live:

```
offline acct-F -> SwitchedNotSignedIn   VerifiedActive=False   9.3s  (was 31.4s)
  "Steam selected the target account but no signed-in session exists, so the
   switch is UNVERIFIED. Expected for an account set to start in offline mode."
online  acct-A -> Completed             VerifiedActive=True
```

## Capability 5, now observed live

With `AutoLoginUser` cleared, Steam was restarted and polled for 36 s:

```
t=2 .. t=36   state=NotSignedIn   activeUser=0   pid=19124   pidIsLiveSteam=True
```

A live `steam.exe` with `ActiveUser == 0` sustained throughout — Steam sitting on
its own account picker. **That is the authentication-required / not-signed-in
detector, confirmed against real Steam** without needing an expired session.

One nuance worth recording: in that state `Get-SavSteamSelectedAccount` still
returned `acct-A`, the previously signed-in account. The marker means *last
selected*, not *currently signed in*. This is exactly why the secondary signal
produces `SwitchedNotSignedIn` rather than `Completed`, and why it is not
consulted for a genuine `AuthenticationRequired`.

A `pid` check was added for the same reason: `ActiveProcess` can retain a dead
pid after a crash, so `NotSignedIn` now requires the recorded pid to be one of
the currently live `steam.exe` pids.

## Capability status after round 2

| # | Capability | Status |
|---|---|---|
| 1 | Detect the installed Steam client | **Verified live** |
| 2 | Detect whether Steam is running | **Verified live** |
| 3 | Identify the active account | **Verified live** |
| 4 | Discover remembered accounts | **Verified live** |
| 5 | Detect that authentication is required | **Verified live** (picker test) |
| 6 | Initiate the supported switching workflow | **Verified live**, all 6 accounts |
| 7 | Start Steam normally | **Verified live** |
| 8 | Detect whether the requested account became active | **Verified live**, incl. the offline case |
| 9 | Fail without corrupting Steam or user data | **Partly** — 19 real switches, nothing corrupted, but no failure deliberately induced |

**8 of 9 verified against real Steam.**

Across roughly 19 real switches this session: no corrupted file, no lost
session, no Steam Guard prompt, no credential handled, and the machine was left
signed in to the account it started on.

## Still not tested

- A deliberately induced failure, to exercise the restore path on real files.
- Retention across a Windows restart.
- More than 6 accounts (this machine has 6 remembered).
- Switching while Steam is mid-update.
- Long-term: whether repeated switching eventually forces re-authentication.

---

# Round 3 — the seven-point sequence, 2026-12-12

Date: 2026-12-12, 11:54–12:00 local
Host: Windows 11 Pro 10.0.26300 · Steam client build 1794536281
Authorised by: the user, explicitly, for this session, naming the sequence below.
Accounts: three of their own, labelled **A**, **B** and **C** throughout. The
mapping from label to account is deliberately not recorded here.

## Pre-flight

Checked before anything was written, as instructed:

| Check | Result |
|---|---|
| Game running (`RunningAppID`) | 0 — none |
| Anti-cheat / overlay processes | none |
| Steam Cloud synchronisation | not running — Steam itself was closed |
| `steam.exe` / `steamwebhelper.exe` | 0 processes |
| `loginusers.vdf` round-trip check | passed for all three targets |
| Preflight `CanSwitch` | true for A, B and C, no blockers, no warnings |

**A stale reading was caught here and is worth recording.** With Steam fully
closed, `ActiveProcess\ActiveUser` still held a non-zero account and a pid.
The pid was dead. This is the first trap in `CLAUDE.md` observed live again:
a reading is only trustworthy when the pid is alive.

## The sequence

Requested: **A → B → C → A → C → B → A**. Steam was signed out at the start, so
the first step was an additional signed-out → A switch.

| # | From | Requested | Verified active | Duration | Password asked | Steam Guard asked | Remembered auth |
|---|---|---|---|---|---|---|---|
| 0 | signed out | A | **A** | 7.6 s | no | no | held |
| 1 | A | B | **B** | 10.2 s | no | no | held |
| 2 | B | C | **C** | 9.3 s | no | no | held |
| 3 | C | A | **A** | 9.3 s | no | no | held |
| 4 | A | C | **C** | 9.3 s | no | no | held |
| 5 | C | B | **B** | 10.0 s | no | no | held |
| 6 | B | A | **A** | 10.0 s | no | no | held |

**7 of 7 verified.** No errors, no unexpected behaviour, no retries.

Every row reached `Completed`, which the verifier returns only after the
observed account id matches the requested one on consecutive stable reads with
a live pid. Nothing was reported on a timeout or a single reading.

### How "password asked" and "Steam Guard asked" were determined

By consequence, not by inspection. SAV does not read Steam's windows and must
not. A password or Steam Guard prompt leaves `ActiveUser` at 0, so the switch
cannot reach `Completed` — it ends at `AuthenticationRequired` instead. Seven
consecutive verified switches is therefore evidence that no prompt appeared.
The harness was written to stop at the first unverified switch and hand the
prompt to the user; it never had to.

Corroborating: immediately afterwards SAV reported **Need Authentication: 0**
across all six remembered accounts.

### A correction to the first run

The first attempt reported step 0 as a failure. Two faults in the test harness,
not in SAV:

1. It expected the outcome string `VerifiedActive`. That is the C# layer's name;
   the PowerShell module calls the same state `Completed`.
2. It re-read `ActiveUser` the instant the switch returned, landing inside the
   2–4 s window where a normally starting client still reports 0 — the second
   trap in `CLAUDE.md`, reintroduced by a redundant check placed outside the
   verifier that exists to handle it.

The switch itself had succeeded. The corrected harness waits for the client to
settle and treats its own reading as a second opinion, not the verdict.

## Persistence

| Test | Result |
|---|---|
| Restart Steam (`-shutdown`, wait for exit, relaunch) | A still signed in, verified in 5.2 s, **no re-authentication** |
| Restart SAV | A shown as the active account, correct last-login time |

Windows restart and power-off persistence are **not** covered here. They need
separate approval and are not claimed.

## What SAV wrote, and what it did not

SAV wrote exactly two registry values per switch:
`HKCU\Software\Valve\Steam\AutoLoginUser` (an account *name*, not a secret) and
`RememberPassword`. The dry run printed the plan before execution and it
matched: `mode=registry-only`, `Planned loginusers.vdf changes: none`.

`config.vdf` and `loginusers.vdf` did change during the run. **Steam wrote
them, not SAV** — it rewrites both around sign-in and shutdown. SAV's only
file-writing path for `loginusers.vdf` is behind `-WriteLoginUsersMarker`,
which was never passed.

No `ssfn` file, no token value, no process memory was read at any point.

## Steam Guard

SAV issued no command that can alter Steam Guard, and touched no file or
registry value related to it. That is an argument from what was written, not an
observation of the setting: confirming Steam Guard is still enabled on each
account is something the user can see in the Steam client, and it has not been
independently verified here.

## Capacity, stated honestly

Six accounts are remembered on this machine. **Three** have `OfflineMode=0` and
so populate `ActiveUser` and can be verified — these are A, B and C. The other
three start offline and, per the known trap, never populate `ActiveUser`; a
switch to one of them is reported `SwitchedNotSignedIn`, never as a success.

So: **three verified remembered sessions**, out of six remembered accounts, out
of an unbounded number of storable records. These three numbers are different
things and are not to be merged.

---

# Session of 2026-12-13 — the real executable

Everything above was driven by the PowerShell reference module. This section is
the first real switching done **through the shipped application**:
`SteamAccountVault.exe`, published from commit `3cb9360` in Release
configuration. The user pressed Switch in the window; nothing here was automated.

**The executable is not digitally signed.** No certificate has been bought and
none is claimed.

## Why the verification is independent

SAV's own verdict is not the evidence. Each reading below comes from
`tools/Read-SavLiveState.ps1`, which reads `HKCU\...\ActiveProcess` directly,
in the user's own shell rather than through this session's tooling, and applies
both staleness rules: a reading counts only while the recorded process id is
**alive**, and it must hold for a multi-second **dwell**. Handles are last-4
only.

**Correction, 2026-12-14.** An earlier version of this section described a
reading taken before the first switch -- `ActiveUser = acct-G` with a dead pid
10848 -- as Steam's documented stale-`ActiveProcess` state. That diagnosis was
wrong. The reading came from the agent's sandboxed shell, whose view of
`HKCU` is a **frozen snapshot**, and 10848 was never Steam's live pid at all.
See "A measurement fault that invalidated one tool" below. No switch result
depends on it: every verification in this document was taken in the user's own
terminal.

## Switch 1 — `acct-G` → `acct-H`, VERIFIED

The user chose the account by name; the identity below is what the registry
reported afterwards, not what was asked for.

| | Before | After |
|---|---|---|
| `ActiveUser` | `acct-G` | `acct-H` |
| `steam.exe` pid | 22400 | **18064** |
| recorded pid alive | yes | yes |
| `steamwebhelper` | 8 | 7 |
| dwell | 6 s, 1 distinct reading | 8 s, 1 distinct reading |

**Verified active.** Four independent facts support it: the account id changed,
`steam.exe` is a **different process** (so the shutdown and relaunch genuinely
happened rather than the window merely being reused), the recorded pid matches
the live Steam and is alive, and the reading did not waver across the dwell.

The user also reported the switch as successful from the application's own
interface. That agrees with the registry, but it is their observation of SAV's
verdict — the registry reading above is what makes this a verified result.

Steam did not prompt for authentication or a Steam Guard code during this
switch.

## Switch 2 — `acct-H` → `acct-I`, VERIFIED

Again chosen by name; the identity is what the registry reported afterwards.

| | Before | After |
|---|---|---|
| `ActiveUser` | `acct-H` | `acct-I` |
| `steam.exe` pid | 18064 | **21268** |
| recorded pid alive | yes | yes |
| `AutoLoginUser` length | 6 chars | **7 chars** |
| dwell | 8 s, 1 distinct reading | 8 s, 1 distinct reading |

**Verified active.** This switch adds one piece of evidence the first could not:
`AutoLoginUser` changed **length**, from six characters to seven. Across switch
1 both accounts' names happened to be six characters long, so that value alone
proved nothing there. Here it moved, which shows the registry write SAV performs
actually landed rather than being inferred from `ActiveUser` alone. The length is
recorded instead of the value because the value is an account name.

Steam prompted for no authentication and no Steam Guard code.

## Switch 3 — `acct-I` → `acct-G`, VERIFIED

Back to the account that was signed in when the session began, which closes the
A -> B -> C -> A loop.

| | Before | After |
|---|---|---|
| `ActiveUser` | `acct-I` | `acct-G` |
| `steam.exe` pid | 21268 | **21060** |
| recorded pid alive | yes | yes |
| `AutoLoginUser` length | 7 chars | **6 chars** |
| dwell | 8 s, 1 distinct reading | 8 s, 1 distinct reading |

**Verified active.** This is the test the other two could not perform: it proves
a remembered session **survives being switched away from and back**, which is
the premise the whole application rests on. Steam's own saved session for
`acct-G` was left alone while two other accounts signed in on top of it, and it
signed straight back in with no prompt. `AutoLoginUser` returned to six
characters, the mirror of switch 2's change.

No authentication prompt and no Steam Guard code at any point in the three
switches.

### What the three switches together establish

| Property | Evidence |
|---|---|
| Steam really is shut down and relaunched | `steam.exe` had a different pid after every switch: 22400 -> 18064 -> 21268 -> 21060 |
| The registry write lands | `AutoLoginUser` changed length 6 -> 7 -> 6 across switches 2 and 3 |
| The reported account is the real one | `ActiveUser` matched the intended target every time, with a live recorded pid |
| No false positive from a stale reading | every verdict held across a full multi-second dwell, 1 distinct reading each |
| Sessions survive round-tripping | switch 3 returned to switch 1's starting account with no re-authentication |
| Steam Guard untouched | no prompt appeared; SAV issued no command that can alter it |

## Coverage so far this session

| Account | Offline flag | Tested as target | Result |
|---|---|---|---|
| `acct-G` | 0 | yes | **VerifiedActive** (switch 3) |
| `acct-I` | 0 | yes | **VerifiedActive** (switch 2) |
| `acct-H` | 0 | yes | **VerifiedActive** (switch 1) |
| `acct-J` | 1 | not yet | cannot verify while offline |
| `acct-K` | 1 | not yet | cannot verify while offline |
| `acct-L` | 1 | not yet | cannot verify while offline |

Three of the six carry `WantsOfflineMode=1`. Per the trap this project already
paid for, those never populate `ActiveUser`, so a switch to one of them is
`SwitchedNotSignedIn` — recorded as that and never totalled as a pass. Bringing
them online is done by the user in Steam's own client; SAV does not touch the flag,
which lives in `loginusers.vdf`.

## After a Windows restart — 2026-12-14

The user restarted Windows between sessions. The reading below was taken **before
Steam or SAV was launched**, about four minutes after boot, so it is the state
the restart itself left behind rather than anything a later launch rewrote.

| | Value |
|---|---|
| last Windows boot | 2026-12-14 14:24:49 |
| uptime at reading | 0.1 hours |
| `steam.exe` | not running |
| `SteamAccountVault.exe` | not running |
| `AutoLoginUser` | still set, 6 chars |
| `RememberPassword` | 1 |
| `ActiveUser` | 0 |
| recorded pid | 0 |

**What this establishes:** the two registry values SAV writes survived a full
Windows restart, and they are the only things SAV writes. `ActiveUser` is 0 and
the recorded pid is 0, which is correct and not a fault -- nobody is signed in
because Steam has not been started yet. The verifier reports `SteamNotRunning`
rather than guessing.

**What it does NOT establish on its own:** that Steam's own remembered
authentication survived. That is a property of Steam's stored session, not of
the two values above, and it can only be observed by launching Steam. It was
deliberately recorded as pending rather than inferred from the registry -- and
then observed.

### Remembered authentication after the restart — VERIFIED

The user launched Steam and reported that it signed in **with no prompt**: no
password, no Steam Guard code. The independent reading immediately afterwards:

| | Value |
|---|---|
| `steam.exe` | running, pid 6452 |
| `steamwebhelper` | 7 |
| `ActiveUser` | `acct-G` |
| recorded pid | 6452, alive |
| dwell | 8 s, 1 distinct reading |
| verdict | **SignedIn as `acct-G`** |

`acct-G` is the account SAV itself selected in switch 3 the previous day. So
the chain holds end to end: SAV wrote `AutoLoginUser`, the value survived a full
Windows restart, and Steam then signed that account in from its own remembered
session without asking for anything.

Two separate sources agree, as they must: the user saw no prompt, and the registry
shows a live pid with a matching account id held across the dwell. Neither alone
would be enough -- "no prompt" could also mean Steam never started, and a
registry reading cannot see a dialog.

**Still outstanding for item 10:** persistence across a complete power-off, which
is a different test from a restart (fast startup can carry state across a
shutdown that a restart clears) and needs the user's separate approval.

### Restart persistence of SAV's own data — VERIFIED

Opened after the restart, before any switch:

- schema version 2, state `Protected`
- all three imported records present and readable
- `accounts.db`, `.bak` and `.bak.1` all 57,344 bytes

That last line matters: the second backup rotation has pushed out the final
plaintext-era file, so the one-launch plaintext window documented in
`KNOWN_LIMITATIONS.md` has now closed for this machine's data. It remains a real
limitation for anyone upgrading, which is why the document keeps it.

## Switch 4 — an offline-mode account: correctly NOT reported as a success

This is the test the whole project turns on: an account that **cannot** produce
a verified result, and whether SAV says so.

Reading taken immediately after the switch:

| | Value |
|---|---|
| `steam.exe` | running, **pid 6164** (new process) |
| `AutoLoginUser` | set, **8 chars** (was 6) |
| `ActiveUser` | **0** |
| recorded pid | 6164, **alive** |
| dwell | **10 s, 1 distinct reading** |
| verdict | `SignedOut` |

Each part of that is load-bearing. The pid changed, so the shutdown and relaunch
really happened. `AutoLoginUser` changed length, so SAV's registry write landed
and named a different account. `ActiveUser` is 0 **while the recorded pid is
alive**, which separates this from the stale-`ActiveProcess` state entirely. And
it held for a full ten seconds, which separates it from the two-to-four-second
zero that appears during every normal startup.

### What SAV itself recorded

Read from `switch_history` in SAV's own database, not from the screen:

| when (UTC) | outcome | verified |
|---|---|---|
| 2026-12-14T11:36:23 | **`SwitchedNotSignedIn`** | **False** |
| 2026-12-13T14:00:09 | `Completed` | True |
| 2026-12-13T13:57:32 | `Completed` | True |
| 2026-12-13T13:53:52 | `Completed` | True |

**SAV refused to claim success for the account that did not sign in**, and
recorded `verified = False` for it, while the three accounts that did sign in
are recorded as `Completed` with `verified = True`. The history agrees exactly
with the three independent registry verifications above: three verified, one
not. This is the single biggest difference from TcNo Account Switcher, whose
terminal state is `launch_requested_login_unverified`, and it is now observed
against a real account rather than a fixture.

### What is NOT established, and two corrections

**The target's identity is inferred, not read.** `ActiveUser` was 0, so there
was no account id to read. The inference is that `AutoLoginUser` held 8
characters where `acct-G`'s name is 6, so a different account was selected --
consistent with one of the three offline accounts, but not proof of which.

**Steam later signed in as `acct-G` on the same pid (6164), and
`AutoLoginUser` returned to 6 characters.** Unexplained at the time of writing.
Steam maintains that marker itself, so it is free to rewrite it; the user may also
have acted in the Steam window. Recorded as an open question rather than
guessed at.

**The remembered-account ORDER is not stable.** Two readings a day apart
returned different orders -- `7340, 5420, 7172, 1396, 0101, 6024` and then
`1396, 7340, 5420, 7172, 0101, 6024`. Steam rewrites `loginusers.vdf` around
sign-in and shutdown and evidently reorders it. **Instructions of the form
"press the 4th card" are therefore unreliable**, and the one given before this
switch was wrong to rely on it. The account list in SAV is built in the order
Steam supplies, so it inherits the same instability. This is a documentation
and guidance problem, not a defect in SAV.

A third note: `Get-SavRememberedAccounts` masks every name field to a fixed
9-character hash (`Protect-SavName`), so account-name lengths cannot be
compared against `AutoLoginUser` through that module. That masking is
deliberate and correct; it just cannot be used for identification.

## A measurement fault that invalidated one tool — 2026-12-14

Two readings of the same registry values, taken within the same minute:

| | The user's terminal | the agent's sandboxed shell |
|---|---|---|
| `AutoLoginUser` | 8 chars | 6 chars |
| `ActiveUser` | 0 | `acct-G` |
| recorded pid | 6164 | 10848 |
| `steam.exe` pid | 6164 | 22400 |

The sandboxed shell's values are **frozen at a snapshot taken before the first
reading of the previous day**: 10848 and 22400 are pids from 2026-12-13, and
neither process exists now. `reg.exe` returns the same stale value, so this is
not a PowerShell provider artifact. The process list is stale the same way.

**Consequences, stated plainly:**

- **No switch verification is affected.** Every reading reported as evidence in
  this document came from `tools/Read-SavLiveState.ps1` run in the user's own
  terminal. That was done so SAV's verdict and the verification would come from
  genuinely separate places; it turned out to matter for a second reason.
- **Two earlier conclusions were wrong and are withdrawn.** The "stale
  `ActiveProcess`" diagnosis before switch 1, and the claim that "Steam later
  signed in as `acct-G`" after switch 4. Both were the frozen snapshot. The
  second was recorded at the time as an open question rather than an
  explanation, which is the only reason it did not become a false finding.
- **An earlier check concluded `HKCU` was not virtualised.** It compared the
  two tools while the real values happened to match the snapshot, so it proved
  nothing. A comparison of two sources is only evidence when at least one of
  them has since changed.

**Rule for the rest of this work:** live system state -- registry, processes,
anything Steam owns -- is read in the user's terminal. The sandboxed shell is for
files, builds and tests, where it has been consistently correct.

## Switch 4, resolved

With the measurement fault accounted for, the state after switch 4 is
unambiguous and was never in doubt in the terminal readings:

| | Value |
|---|---|
| `steam.exe` | running, pid 6164 |
| `AutoLoginUser` | 8 chars -- a different account from `acct-G`, whose name is 6 |
| `ActiveUser` | **0**, held across two separate dwells of 8 and 10 seconds |
| recorded pid | 6164, **alive** |

The user reports Steam "signed in normally" -- meaning the client opened and
behaved normally, which is exactly what an offline-mode account looks like
from the outside. `WantsOfflineMode=1` accounts never populate `ActiveUser`,
so a normal-looking Steam window alongside `ActiveUser = 0` is the expected
combination, not a contradiction.

**SAV recorded `SwitchedNotSignedIn`, `verified = False`.** That is correct.
The switch mechanically succeeded and the account did not come online, and SAV
reported exactly that rather than claiming a success it could not verify.

## What the interface showed, on real data

From a screenshot of the running application (contents described; no account
name, persona name or identifier is reproduced here or anywhere in this
repository):

| Tile | Value | Agrees with |
|---|---|---|
| Total Accounts | **9** | 6 remembered by Steam + 3 imported from `catalog.json` |
| Remembered by Steam | 3 | the three with `OfflineMode=0` |
| Start Offline | 3 | the three with `WantsOfflineMode=1` |
| Need Authentication | **0** | no account was ever put in that state |
| Previously Remembered | 3 | the three imported records, which match no Steam session |

Eight cards are visible; the ninth is the imported record whose `archived` flag
was carried over, correctly hidden until "Show archived" is used.

Three things worth recording because they confirm, on the user's own data, what
until now was only pinned by tests:

1. **The imported records render exactly as predicted.** Each shows
   "Previously Remembered", "Last login: Never", and -- in place of a Switch
   button -- **"Open Steam to sign in"**. That is the `CanSwitch == false`
   path, which `A_record_with_no_steam_identity_at_all_still_renders_and_saves`
   pins. The record shape had never existed before the import, and it renders
   correctly.
2. **The footer reads "High protection -- Your names and notes are encrypted
   for this Windows account"**, with the green indicator. That is the
   `Protected` state, and it is true of this database.
3. **The offline account's card shows a last login of 14:36 on 2026-12-14**,
   which is 11:36 UTC -- matching the `SwitchedNotSignedIn` row in
   `switch_history` to the minute. The switch did reach an offline account.

The title bar reads **v0.9.0**. The version has not been raised to 1.0.0 and
must not be until the remaining acceptance items genuinely pass.

# Two different claims, kept apart from here on

Earlier rounds in this document blurred a distinction that matters, and the
blurring under-reported what had actually been achieved. **Switching to an
offline-mode account and verifying which account is active are two separate
capabilities, with separate evidence.**

| | Switching to an offline account | Verifying the active offline account |
|---|---|---|
| **Status** | **Works. Proven on real Steam, 2026-12-14.** | **Mechanism implemented 2026-12-14; not yet confirmed on real Steam.** |
| **Evidence** | Switch 4 of round 4: Steam shut down and relaunched, a new client appeared (pid recorded, alive), `AutoLoginUser` changed to the target, and the offline account's card showed a last login matching `switch_history` to the minute. Steam asked for no password and no Steam Guard code. | None yet from a real run. Seven unit tests, five shell tests and five revert-checks, all against fixtures. |
| **What was wrong before** | Nothing. The switch itself succeeded. | SAV could not tell WHICH account was active, because `ActiveUser` stays 0 for an offline session, so it reported `SwitchedNotSignedIn` -- correct but uninformative -- and no card showed as active. |

So the earlier `SwitchedNotSignedIn` result was **not a failed switch**. It was a
successful switch that SAV declined to claim, which is exactly what it was
built to do when it cannot verify. The gap was in verification and in the
interface, and that gap is what the current work addresses.

**Consequence for testing:** the switching capability does not need retesting.
Re-running proven switches would add nothing and would move accounts around for
no reason. What needs real-Steam evidence is narrower:

1. That `OfflineSessionEvidence` names the right account from a live offline
   session -- testable with **no switch at all**, by reading a session that
   already exists.
2. That a switch to an offline account now ends in `OfflineSessionVerified`
   rather than `SwitchedNotSignedIn` -- this one does need a single switch,
   because the outcome is produced by the switch path.
3. That the card reads **Active - Offline** and the account counts as active.

Each account stays in whichever mode it is already in throughout. SAV never
writes `loginusers.vdf` and never clears `WantsOfflineMode`; the adapter's
entire write surface is two registry values, `AutoLoginUser` and
`RememberPassword`.

# Round 5 — the offline verification mechanism, 2026-12-14

**What this round tests:** only the new verification mechanism and the
Active - Offline indicator. The switching capability was already proven and
was deliberately not retested; no account's online or offline mode was changed
at any point, and no switch was performed in this round at all.

## Method

Steam was closed and still pointed at the offline account from round 4, so
simply launching it reproduced the exact state the new code has to read. Two
independent observers ran at the same time:

1. `tools\Watch-OfflineSwitch.ps1`, polling every 250 ms, recording when a
   `steam.exe` appeared, its `Process.StartTime`, and any change to a login
   timestamp in `loginusers.vdf`.
2. A console harness driving the **shipping** `WindowsSteamAdapter` and
   `ActiveAccountVerifier` against the live client, forcing the offline path
   for every remembered account so the negative cases were exercised too.

## Result — VERIFIED

| Observation | Value |
|---|---|
| Steam client started | **16:19:05** (pid recorded, alive) |
| `ActiveUser` throughout | **0** — `NotSignedIn`, the offline signature |
| Offline account's login record rewritten | **16:19:07**, by Steam |
| Gap, measured two ways | **1.3 s** (watcher) / **2 s** (whole-second stamps) |
| Verifier outcome for that account | **`OfflineSessionVerified`** |
| Verifier outcome for the other five | **`OfflineNoSession`** — all declined |

The five declines matter as much as the one pass. Three of them are
offline-flagged accounts whose login records date from 12-06, 12-08 and
earlier: the process-start anchor rejected every stale record, which is the
single thing standing between this mechanism and a false success.

**What this run exercised that no fixture could:** `Process.StartTime`
handling on a real process, the real VDF `Timestamp` parsing and key casing,
and the SteamID64 to AccountID mapping. All three were previously untested
against live data.

This is also the **second independent measurement** of Steam stamping an
offline login: round 4 gave 14:36:14 to 14:36:17 (3 s) and this round gives
16:19:05 to 16:19:07 (2 s). Both are far inside the 8-second offline dwell,
and `OfflineEvidenceGrace` covers a slower machine.

## A defect this run exposed, in the test tool

`Watch-OfflineSwitch.ps1` printed a **full SteamID64** on its first real run.
Its masking helper read `if ([string]$s.Length -le 4) { return [string]$s }`,
which casts the *length* rather than the value, making the test `"17" -le 4`;
PowerShell compares that as strings, `"17"` sorts below `"4"`, and the function
returned the value unmasked. Fixed, self-tested against a 17-digit input, and
recorded in `CLAUDE.md`. The identifier guard could not have caught it: the
guard scans files, and this was runtime output to a terminal. No committed
file contains the value.

## The interface, confirmed from a screenshot of the running app

| Element | Shows | Correct? |
|---|---|---|
| The offline account's card | **Active - Offline**, green marker | Yes |
| Its Switch button | **Greyed out** | Yes - `CanSwitch` is false for the session you are in |
| Its last login | 12/14/2026 4:19 PM | Matches the 16:19:07 stamp |
| The other two offline accounts | **Starts Offline**, Switch enabled | Yes - the preference, not a claim about now |
| Need Authentication tile | **0** | Yes - an offline launch is not an auth failure |
| Tiles | 9 total = 3 remembered + 3 start offline + 3 previously remembered | Consistent |

### One defect the screenshot exposed

The hero banner above the list read a plain **"Active Account"** in green while
the card immediately below it read **"Active - Offline"** about the same
session. The banner's label was a fixed string rather than the account's own
status, so it could never say anything else. Two surfaces describing one
session differently is precisely what the five distinct states exist to
prevent.

Fixed: the banner's text and its marker colour now bind to the active
account's `StatusText` and `StatusColor`, the same properties the card uses,
so they cannot drift again.

**Correction, 2026-12-14.** This paragraph originally said the fix was "pinned
by `The_banner_and_the_card_say_the_same_thing_about_one_session`". An
independent review showed it was not. `ActiveAccount` is a *reference into*
`Accounts`, and that test's fixture holds one account, so `banner` and `card`
were the same object and two of its three assertions compared a property with
itself. Reverting the XAML left it green. The test now asserts the value the
banner is handed and that it is no longer the old fixed label; the XAML half
is pinned by `MarkupBindingTests` rows for `ActiveAccount.StatusText` and
`ActiveAccount.StatusColor`, which is where it always lived.

## Round 5b - one offline to offline switch, end to end

One switch, performed in SAV by the user, from the offline account of round 5
to a different offline account whose last login was 12-06. Neither account's
mode was changed.

| Observation | Value |
|---|---|
| New client started | **16:27:43** (pid recorded; the pre-switch client had exited) |
| `ActiveUser` after the switch | **0** - `NotSignedIn`, as an offline session must be |
| Steam stamped the target's login record | **16:27:44**, one second after the client started |
| Verifier outcome | **`OfflineSessionVerified`** |
| `switch_history` row | **`OfflineSessionVerified`, `verified = True`**, written 16:27:52 |

### The before and after, on the same machine

| When | Outcome | `verified` |
|---|---|---|
| 14:36:23, old code | `SwitchedNotSignedIn` | False |
| 16:27:52, new code | **`OfflineSessionVerified`** | **True** |

The same kind of switch to the same kind of account. The earlier row was never
a failed switch - it was a successful one SAV could not vouch for.

### The strongest single piece of evidence here

The account verified in round 5 (`acct-J`, stamped 16:19:07) is **now
declined**, because the client running at the time of this reading started at
16:27:43. The anchor therefore discriminates between *sessions*, not merely
between accounts: a login record that was valid evidence eight minutes earlier
stops being evidence the moment a new client starts. That is precisely the
property that prevents a stale record from being read as a fresh sign-in, and
it was observed rather than argued.

The 8-second gap between Steam's stamp (16:27:44) and SAV's recorded outcome
(16:27:52) is the offline dwell elapsing, as designed.

### A reporting flaw in the watcher, fixed

`Watch-OfflineSwitch.ps1` reported the stamp as "518.3s after the client
started". It was taking the earliest pid it had ever *seen*, including the
pre-switch client that had since exited. `GetSteamStartedAt` takes the
earliest among those still *running*, so the tool now does the same. This was
a flaw in the observation tool only; the shipping code was never affected, as
the independent probe's agreeing verdict shows.

## Still outstanding in this round

## Round 5c - persistence across a Steam restart, and the review that followed

Two things happened in this round: the user restarted Steam without switching,
and an independent security review of the offline feature came back. They are
reported together because the review's fixes were verified against the live
client that the restart produced.

### The restart itself

The user closed Steam completely and reopened it, with no switch and no change
of mode. Three observers again:

| Observer | Reading |
|---|---|
| Watcher (250 ms poll) | new `steam.exe` at **16:32:41**; `STAMP CHANGED for acct-C -> 16:32:44` |
| Live probe, shipping code | one client, started 16:32:41; `ActiveUser` **0**; `acct-L` -> `OfflineSessionVerified` |
| The account's mode | unchanged; `WantsOfflineMode` never written |

Steam came back into the **same offline account** and stamped it 2.4 seconds
after the client started. SAV verified it from the new session's own record,
not from the previous one -- the record from 16:27:44 belongs to a client that
no longer exists, and the anchor moved with the restart.

**Acceptance item 8 - "verify offline-session persistence after restarting SAV,
Steam and Windows" - is now satisfied for SAV and for Steam.** The Windows
restart is the remaining third and needs separate approval.

### What the review found

A general-purpose agent reviewed only the offline feature, with no authority to
change anything and no access to the live client. It reported one critical
finding, two high and eight medium. **The critical one was real, reproducible
and mine:**

`OfflineSessionEvidence.Identify` bounded login timestamps from below and not
from above. A record dated *ahead of the wall clock* therefore won "newest
since the client started" in every session until the clock caught up -- and
permanently, because Steam only rewrites that stamp on the account's next
successful login. SAV would have reported `OfflineSessionVerified` naming an
account Steam never signed in, and the card would have read Active -- Offline
for it on every launch. A future stamp needs no attacker: a dual-boot Linux
writing localtime to the RTC, a dead CMOS battery, or a resumed VM snapshot
produces one.

I reproduced it with two tests before changing any code, and both went red
against the shipped tree. Fixed, with the record skipped rather than treated as
fatal so one bad row cannot disable the feature.

The other findings acted on, each with a revert-check that goes red:

| # | Finding | Fix |
|---|---|---|
| H2 | `GetProcessesByName("steam")` matches on name alone, so any `steam.exe` could drag the anchor earlier; the rule had **no test of any kind** | Confirm the module path against the install; extract the rule as a pure function and give it six tests |
| H3 | An out-of-range `Timestamp` threw past the account loop's catch list, and `Refresh` runs from `ShellViewModel`'s constructor -- **one corrupted number stopped SAV starting, every launch** | Range-check before converting; wrap the one unguarded read; four tests drive the real parser against damaged files |
| M4 | The poll shared the predicate but not the verifier's gates, so an online account signed out to Steam's picker read Active -- Offline, re-asserted every five seconds | Both gates added to the poll |
| M5 | The engine's already-active check was keyed on `ActiveUser`, false for an offline session, so it would restart Steam to reach the session the user is in | Guard moved into the engine, where `Invoke-SavSwitch` also passes |
| M6 | The banner test compared an object with itself | Rewritten; the overclaim above corrected |
| M7 | Nothing in the whole test tree subscribed to `PropertyChanged`, so both new notification hooks could be deleted silently | A subscription test |
| M8 | `ClockSlack` could be widened from 5 s to 29 minutes with the suite green | A fixture at -60 s; the comment's wrong two-clocks rationale corrected |
| M9 | The card, compact-row and table-row highlights still fired on `IsActive` alone, so the one row the user is looking for did not stand out during an offline session | `IsAnyActive` |
| M10 | `OfflineSignInAt` had no consumer at all, while its comment said it existed so the report could show what the verdict rests on | Carried onto the report and printed in the diagnostic |
| M11 | `SwitchedNotSignedIn` drew the same green tick as a verified switch, beside a message saying UNVERIFIED | A fifth step state |
| L12 | `Decide` returned `ActiveOffline` for an account Steam has forgotten | Both active states now require a session |
| L13/L14 | Preflight's warning and the limitations doc still described the old "cannot be verified" behaviour | Both corrected |

The review also reported **no security finding**, having traced what is read,
what is written and what can reach a log: reads remain the registry's
`ActiveProcess`, process metadata, `loginusers.vdf` read-only and
`config.vdf`'s `Accounts` block; the feature writes nothing; the adapter's
whole write surface is still `AutoLoginUser` and `RememberPassword`; and no
account name, persona name or raw AccountID reaches a log. It measured the
poll's cost on the live install at **40 ms cold, 13-14 ms warm**.

Two findings were **not** acted on and are recorded instead: the review's own
suspicion about `ClockSlack` being wider than the shutdown settle (unmeasured
either way, and it biases toward a false negative), and `L15`, where a
poll-detected session leaves "last seen" stale until the next full refresh.

**Counts after this round: 494 tests** (439 unit + 55 desktop), 0 failed.
Eight revert-checks, all red and restored.

## Round 6 - the stale-binary detour, and a real plaintext write

### A screenshot that looked like a regression and was not

Preparing the Windows-restart test, the user switched to an offline account
and sent a screenshot. The card read **Starts Offline**, not Active --
Offline, with no active-account banner. Against the file evidence -- client
launched 18:05:43, that account stamped 18:05:46 -- this looked like a
regression from the same morning's fixes, and specifically like the new gate
that stops a card claiming an offline session while someone is signed in
online.

It was not. The sidebar read **v1.0.0**, and nothing in the current tree can
print that: the version is bound to the assembly's own value, which is 0.9.0,
after an earlier fix removed a hardcoded `v1.0.0` from the markup. The
running binary was `publish/portable/SteamAccountVault.exe`, **built 7
December** -- nine days before offline verification existed. The card was
correct for its age.

The lesson is cheap to state and was nearly missed: **a version string on
screen is evidence about which code produced the rest of the screen.** Read it
before diagnosing the behaviour around it.

### The real finding underneath

That build predates the DPAPI work of 12 December, so it does not know the
database is encrypted. Inspecting `accounts.db`:

| row | alias | alias_key | created |
|---|---|---|---|
| 1 | ciphertext | 64-char digest | 12-13 13:37 |
| 2 | **PLAINTEXT(7)** | **PLAINTEXT(7)** | **12-14 19:15** |
| 3 | ciphertext | 64-char digest | 12-13 13:37 |
| 4 | ciphertext | 64-char digest | 12-13 13:37 |

The file is stamped schema version 2 -- encrypted -- and row 2 is a v1-shaped
row written into it on the evening of 14 December, after that day's session
ended, by the 7 December build. An uncheckpointed write-ahead log beside the
database carries the same 22:15 local timestamp, which corroborates it.

Scope, stated precisely: **one alias**, belonging to the account ending
`acct-A`. No credential, password or Guard secret is involved; SAV never
holds those. The broken `alias_key` also means duplicate-name detection is
wrong for that row alone.

> **Correction, same day.** This paragraph first read "a byte-level grep of
> the database for every account and persona name on this machine returns
> nothing, so the exposed value is a label the user typed". **That was wrong,
> and it understated the exposure.** The grep covered `accounts.db` and not
> `accounts.db-wal`, and the write was never checkpointed, so the whole of it
> still lives in the write-ahead log. Re-run across both files, the log
> contains the account's real **alias** and its Steam **account name** in the
> clear. The account name is expected -- SAV stores Steam's own names
> unencrypted on purpose, because Steam keeps them unencrypted in
> `loginusers.vdf` a directory away. The alias is not: it is a DPAPI-protected
> field, it is a real identifier rather than an arbitrary label, and it is
> readable by anything that can open the file.
>
> Two lessons, both already in this repository's trap list and both re-earned:
> an assertion about what a SQLite database does **not** contain must read the
> `-wal` and `-shm` beside it, because an uncheckpointed write is on disk and
> invisible to the main file; and a reassuring negative result deserves more
> scrutiny than an alarming one, not less.

Note also that the footer currently reads "High protection -- your names and
notes are encrypted for this Windows account". For three of the four records
that is true. For this one it is not, and the footer cannot tell, which is
precisely the documented `Protected`-over-unmarked-plaintext gap.

**This was already on the documented-not-fixed list** as "a v2 file with
unmarked plaintext still reports `Protected`". It has now happened to real
data, which moves it off that list. Repair is pending the user's approval.

### What the current build does in this state

With `0.9.0+4a0ca99` running against the live 18:05 offline session, the card
reads **Active -- Offline**. That is the result this round was for, and it
exercises a case no fixture reproduces:

The previous session was **online**, and Steam does **not** clear
`ActiveProcess\ActiveUser` when it relaunches into offline mode. The registry
therefore still held a non-zero value naming the previous online account while
an offline account was actually live. Two guards had to hold at once: the
existing stale-pid rule, which refuses an `ActiveUser` reading whose process is
dead, and this morning's new gate, which refuses to call a card active-offline
while anyone is signed in online. Had the first failed, the verifier would have
reported `IdentityMismatch`; had the second over-fired, the card would have
read Starts Offline. Neither happened.

Round 5 could not have caught this: its previous session was also offline, so
`ActiveUser` was already 0 and the stale-value path was never entered.

## Round 7 - persistence across a Windows restart (acceptance item 8, closed)

A full Windows restart, with the machine left on an **offline** account. This
is the third and last leg of item 8; the SAV and Steam legs were closed in
rounds 5 and 5c.

### Before the restart

| | Value |
|---|---|
| Client launch | 18:05:43 |
| `acct-C` login record | 18:05:46 (+3s) |
| `AutoLoginUser` | set, 7 chars |
| `ActiveUser` | **stale**, naming the previous ONLINE account |
| Card in SAV `0.9.0+4a0ca99` | **Active -- Offline** |

### Immediately after the restart, before Steam ran

| | Value | Reading |
|---|---|---|
| `steam.exe` | not running | **Steam does not auto-start on this machine** |
| `AutoLoginUser` | set, 7 chars | the selection survived |
| `ActiveUser` | **0** | `ActiveProcess` is volatile and the reboot cleared it |
| Offline flags | 3 of 6 | untouched; SAV has no code path that writes this field |

Worth stating because it bounds an earlier finding: the stale `ActiveUser`
left by an online-to-offline switch does **not** survive a reboot. The guard
that ignores it matters within a session, not across one.

Steam not auto-starting is a real property of this machine, not a failure. The
user opened Steam the normal way; SAV did not launch it, deliberately -- item 8
asks that the account return through Steam's own startup, and a launch
orchestrated by the tool under test would weaken the evidence rather than
support it.

### After Steam was opened

| Observer | Reading |
|---|---|
| `bootstrap_log.txt` | client launched **18:29:28** |
| `loginusers.vdf` | `acct-C` stamped **18:29:30** -- a NEW record, replacing 18:05:46 |
| Shipping adapter + verifier | client start 18:29:27, `ActiveUser` 0, `NotSignedIn` |
| Verdict for `acct-C` / `acct-L` | **`OfflineSessionVerified`**, at 18:29:30 |
| Verdict for the other five | **declined**, every one |

**Steam re-stamps the login record after a reboot.** That was the open question
and the answer settles item 8: the prediction written down before the reading
was that a new stamp closes it and no new stamp forces a decline. A new stamp
arrived, 2 seconds after launch, matching the 1-3 second signature of every
offline login measured in rounds 5, 5b and 5c.

The declines carry as much weight as the pass. Among them are an
offline-flagged account last seen **two days** earlier and another last seen
**eight days** earlier, plus the online account stamped nine hours before. No
stale record was mistaken for this session, across a boundary where every
process id and every start time is new and nothing could be carried over.

This also exercises the path-confirmed process anchor added earlier the same
day, which had never run against a cold-booted machine: it resolved the client
start correctly at 18:29:27 rather than declining, so the module-path check
does not misfire on a fresh boot.

One reporting artifact, stated so the table is not misread: the probe declines
print as `Unverified` rather than `OfflineNoSession` because the probe's own
timeout is shorter than the evidence grace window. That is the probe's
configuration, not the product's -- the shipping timeout is 150 s against a
20 s grace.

### Item 8 status

| Restart | Offline session | Online session |
|---|---|---|
| SAV | verified (round 5) | verified |
| Steam | verified (round 5c) | verified |
| **Windows** | **verified (this round)** | verified (12-16 09:23) |

## Round 8 - repairing the plaintext row

Done with the user's explicit approval, after they had first declined on the
strength of a scope claim of mine that was too reassuring (see the correction
in round 6).

**Method.** The repair re-saves the damaged record through the shipping
`AccountStore.Save`, so the ciphertext and the `alias_key` HMAC are produced by
the same code the app reads with. Reimplementing either in a one-off script
could have written a row the app can no longer open, which is a worse outcome
than the plaintext it was fixing. A backup was taken first; `secure_delete`,
`wal_checkpoint(TRUNCATE)` and `VACUUM` followed, to clear the old bytes from
freed pages and fold away the uncheckpointed log.

**Result.** Every row below was re-confirmed from the user's own shell, which
matters more than it sounds: `%LOCALAPPDATA%` is private to the agent's shell,
so the first readings of the shapes and the read-back -- taken there -- could
not have settled this on their own. A search for a redirected copy under
`%LOCALAPPDATA%\Packages`, `VirtualStore` and `%APPDATA%` found none, so there
is no second store holding the old bytes.

| Check | Before | After |
|---|---|---|
| Stored shapes | 1 of 4 rows plaintext alias + 7-char key | **4 of 4 ciphertext, 64-char HMAC** |
| Read back through the store | - | **4 of 4 aliases return at their correct lengths** |
| Plaintext scan, database and all sidecars | alias present in the `-wal` | **alias absent everywhere** |
| Pre-repair backup | - | **removed** |
| Protection state | `Protected` (overstating) | `Protected` (now true) |

The read-back matters as much as the shapes: ciphertext that cannot be
decrypted looks identical to ciphertext that can, so the shapes alone would
have proved nothing about whether the user's data survived.

The Steam **account name** still appears in the clear and that is correct, not
a miss. SAV stores Steam's own names unencrypted on purpose, because Steam
keeps them unencrypted in `loginusers.vdf` a directory away.

**The recovery acceptance grid was re-run on the same tree**: 1,152 rows,
**0 failures, 0 hollow passes**, every counter on its documented baseline.

### Two process failures in this round, both the agent's

1. **A delete that silently did nothing.** `rm -f` from the sandboxed shell
   reported success for all three backup files and removed none of them;
   the user's shell listed them moments later, unchanged. Copies and writes
   from that same shell did land, which is what makes the failure easy to
   miss.
2. **A scan that fabricated a finding.** A PowerShell loop kept the previous
   file's bytes in `$text` when the read threw on a file SAV holds open, and
   then reported three files as containing plaintext they did not contain.
   The false result was alarming rather than reassuring, which is the only
   reason it was questioned rather than believed.

Both are now trap rows in `CLAUDE.md`. The second is the mirror of round 6's
lesson: there, a reassuring negative went unchecked; here, an alarming
positive was checked and turned out to be an artifact. Neither direction is
trustworthy without knowing how the measurement can lie.

### Still open after this round

- ~~**The product gap is not fixed.**~~ **Fixed the same day**, in the commit
  after this one: `AccountStore.RepairUnprotectedRows` encrypts such rows on
  open, and `SomeRecordsStillPlainText` stops the footer claiming protection
  over any it cannot repair. See `docs/DPAPI_DESIGN.md` section 6. The hand
  repair recorded above is what the app now does by itself.
- `.kept-` backup copies from 18:16. **The first attribution written here was
  impossible and is withdrawn**: it blamed the three SAV processes killed at
  18:37, but all three started *after* the reboot, which happened between
  18:16 and 18:27, so none of them can have written a file stamped 18:16. The
  pair running at 18:16 was the 7 December portable build from the first
  screenshot and the build launched at 18:16:23. The engine preserved rather
  than overwrote, which is the safe direction. Single-instance handling is
  still worth a look, but on the 18:37 evidence -- three at once -- not on
  these files.
- `demo.db`, `demo.db.bak`, `demo.db.bak.1` and the `catalog.json` copies
  remain in the application folder, pending the user's decision.

## Round 9 - Steam Guard, acceptance item 11

**Confirmed by the user on 2026-12-17: Steam Guard is still on.**

Read in the official client, Steam -> Settings -> Security, for the account
signed in at the time -- which is the account that did the most switching
across rounds 5 to 8, including the online-to-offline switch and the Windows
restart. **Opening that page changes no account's mode**, which is why this
was the route chosen: nothing here asked them to sign an account in or out, or
to leave offline mode.

**Scope, stated rather than implied.** One account was checked, not six. The
other five are not covered by this result and the table below does not pretend
otherwise. What makes one account proportionate evidence is the half of this
that does not depend on the user at all:

### SAV's complete write surface, audited the same day

| Searched for | Found |
|---|---|
| Every registry write in `src/` | **Two values**, both in `WindowsSteamAdapter`: `AutoLoginUser` and `RememberPassword`, plus the same two restored on rollback. Nothing else in the application writes to the registry |
| How Steam's own files are opened | `FileMode.Open, FileAccess.Read` at all three sites (`loginusers.vdf`, `config.vdf`, the bootstrap log). The handle is read-only, so Windows refuses a write through it regardless of intent |
| Any write, delete, move, copy or create naming `ssfn*`, `loginusers`, `config.vdf`, `machine_auth` or `ConnectCache` | **None** |

So SAV has no code path that could disable, downgrade or bypass Steam Guard on
any account, checked or unchecked. The audit is a property of the code; the
confirmation is a property of one account at one moment. Together they close
item 11 for the account tested and bound the risk for the rest. They do not
establish that Guard is on for the five accounts nobody looked at, and no
sentence in this document should be read as saying they do.

**Acceptance item 11: PASSED, for the account tested.**

## Round 10 - installer, upgrade and uninstall, 2026-12-17

Run from the user's own shell, not the agent's: `%LOCALAPPDATA%` and HKCU are
private to the sandbox, so an install test run there would have measured a
copy of the machine rather than the machine.

### What was already on the machine

The registry pointed at a real install in a folder the user chose,
v0.9.0, built 7 December -- the build that writes v1-shaped plaintext rows
into a v2 file. Its product version names commit `7a4bc335...`, and
`git cat-file` reports no such object: it was built from a tree that was never
committed, so nothing about its behaviour can be audited from this repository.
Upgrading it was therefore also the fix for that hazard.

Separately, `%LOCALAPPDATA%\Programs\SteamAccountVault` -- the installer's
DEFAULT location -- holds 1,469 files and 540 MB in three subfolders named
`0.4.0`, `0.5.0` and `0.5.1`, with no `SteamAccountVault.exe` and no owner
mark. It is not an NSIS install. It has been left alone and is reported here
rather than cleaned up.

### Results

| Test | Result |
|---|---|
| Upgrade 0.9.0 -> 1.0.0, silent, target from HKCU | exit 0; exe 0.9.0.0 -> 1.0.0.0; `DisplayVersion` 1.0.0; 422 files |
| Account data and preferences across that upgrade | **byte-for-byte identical**, `accounts.settings.json` included |
| Documents / Steam root across the upgrade | 35 -> 35, 84 -> 84 |
| Uninstall | exit 0; install folder removed **completely**, no leftovers |
| Account data across the uninstall | **byte-for-byte identical** -- kept, as the final message promises |
| Steam after the uninstall | `loginusers.vdf` and `config.vdf` present, `HKCU\Software\Valve\Steam` intact, root count unchanged |
| SAV's own registry after the uninstall | uninstall key gone, `Software\SteamAccountVault` gone, Start menu folder gone |
| The install folder's parent | still there -- `RMDir` without `/r` did not climb |
| Clean install into an empty folder | exit 0; 422 files, owner mark, `Uninstall.exe`, registry entry, Start menu |
| Install into `$DOCUMENTS` | **exit 2**, and all **117,301** entries under Documents unchanged |
| Install into `$PROFILE` | **exit 2**, nothing written |
| Install into a folder holding somebody else's 11 files | **exit 2**, all 11 untouched, no exe, no owner mark |
| Install while SAV is running | **exit 2**, executable untouched |
| Three launches of the installed build | one process -- single instance holds |
| All four artifacts against `SHA256SUMS.txt` | four OK, exit 0, no warnings, on the file exactly as it ships |
| A stranger's files in SAV's own folder at uninstall | all six kept, after the manifest fix below |
| `SAV_v1.0.0_Source.zip` against `git ls-files` | no extra entry, and no entry differing in content from HEAD |

Every row above was re-run against the final `SAV_v1.0.0_Setup.exe`, SHA-256
`d3d99a7a93da4ed911d9964da270ff23dc2038fa27cba05b3daf5fc95e93502f`, after the
`.nsi` changed. An earlier pass of the same table ran against 0.9.0 bytes and
is superseded by this one.

### The upgraded build can READ the data, not just leave it alone

Identical bytes prove the installer did not touch the file. They do not prove
the new code can open it, so that was checked separately, after the upgrade,
against the real database. Schema version **2**. Four records. Every column
the repair touches:

| Column | Present | Encrypted | Not encrypted | Decrypted |
|---|---|---|---|---|
| `alias` | 4 | 4 | **0** | 4, at 4/3/5/7 characters |
| `group_name` | 1 | 1 | **0** | 1 |
| `notes` | 0 | 0 | **0** | - |

All four `alias_key` values are 64-character hex HMACs, not uppercased
aliases. `errors.log` has not been written since 12 December and no crash
note exists. The alias lengths are the same four measured before the upgrade.

Two things about that check are worth keeping. It tests with `GLOB`, not
`LIKE`: `LIKE` is case-insensitive in SQLite, so it would count a value
beginning `DPAPI1:` as protected, which is exactly the blind spot
`DPAPI_DESIGN.md` section 6 names. And its first run reported all four
aliases as undecryptable -- the check's fault, not the data's, because
`DpapiProtector` protects with additional entropy
(`SteamAccountVault.metadata.v1`) and the script passed `$null`. An alarming
result from a tool written in the same hour deserves more suspicion than a
reassuring one, not less.

### "Never deletes unrelated user files" -- failed first, then fixed

The requirement was that uninstalling never deletes unrelated user files, and
the first canary run showed it was NOT met. Two protections were needed, not
one.

The install-time guard was already there: the installer **refuses** a folder
that already holds anything not its own, so SAV's program folder is never
shared from the start. Case A confirms it -- a folder seeded with 11 foreign
files got exit code 2 and all 11 untouched.

But that guard cannot stop someone putting a file into the program folder
*afterwards*, and the uninstaller then deleted by wildcard:

| File dropped in after installing | Before the fix | After |
|---|---|---|
| `holiday.jpg` | kept | kept |
| `important.txt` | kept | kept |
| `mine\x.txt` (a folder SAV did not create) | kept | kept |
| `other.exe` | **deleted** by `Delete "$INSTDIR\*.exe"` | **kept** |
| `mydata.json` | **deleted** by `Delete "$INSTDIR\*.json"` | **kept** |
| `de\mine.txt` | **deleted** by `RMDir /r "$INSTDIR\de"` | **kept** |

Three of six deleted is not "never". Calling it ordinary installer behaviour
would have been waving through a criterion that had failed, so the uninstaller
was changed instead. `tools/package.ps1` generates
`installer/uninstall-files.nsh` from `$portableStage` -- the same tree the
installer packs with `File /r` -- giving one `Delete` per installed file and
one **non-recursive** `RMDir` per directory, deepest first. 436 lines for this
build. The wildcards and the fourteen `RMDir /r` lines are gone, and a missing
manifest fails the NSIS build rather than falling back to guessing.

After the fix all six canary files survive, both directories survive, and all
422 of SAV's own files are still removed. Outside the install folder nothing
is touched at all: Documents, Steam, the data folder and the parent folder
were measured before and after every run.

### Four defects in the release artifacts, none of them in the product

Found by building the artifacts and then reading them, which no test does.

1. `SHA256SUMS.txt` had its three comment lines and the blank separator
   collapsed onto ONE space-joined line. PowerShell's `,` binds tighter than
   `+`, so the array literal was parsed as a string plus an array. Confirmed
   by running the literal: 1 element, not 4.
2. The em dash in that header was double-encoded, because `package.ps1` is
   UTF-8 with no BOM and Windows PowerShell 5.1 reads such a file as ANSI.
3. `Set-Content -Encoding UTF8` wrote a BOM onto line 1, where `sha256sum -c`
   calls it malformed.
4. `tools/__pycache__` shipped inside `SAV_v1.0.0_Source.zip`. `.gitignore`
   does not filter that zip. The zip's entry list now matches `git ls-files`
   exactly, with nothing extra.

A version guard was added with them: the packager reads the built
executable's `FileVersion` and refuses to continue when it disagrees with
`-Version`. Run against the stale 0.9.0 binary it fails with the real message,
so it is a guard and not a comment.

A fifth, found after the first four and worse than any of them, because it
had been reported as PASSING. `SHA256SUMS.txt` was written with CRLF, and
`sha256sum -c` takes the CR as part of the filename:

    sha256sum: 'SAV_v1.0.0_Setup.exe'$'\r': No such file or directory
    SAV_v1.0.0_Setup.exe: FAILED open or read

All four entries failed. The run that had reported four OKs stripped the CRs
into a temporary copy first, so it verified a file nobody receives. The
manifest is now joined with LF through `UTF8Encoding($false)` and the blank
separator line is gone, and on the file exactly as it ships `sha256sum -c`
gives four OKs, exit 0, no warnings.

### Still outstanding, and needing the user

- ~~Persistence across a full power-off.~~ Passed -- round 11.
- A seventh and an eighth account added through the official client. Seventh
  listed and switched both ways -- round 12, but discovery needed a full
  refresh (see round 13). Eighth outstanding.

Both must be run against the INSTALLED 1.0.0 in the user's install folder,
because that is what ships.

## Round 11 -- persistence across a full power-off (2026-12-18)

Run against the INSTALLED 1.0.0 in the user's install folder. Real
machine, real accounts, no switch performed. Read-only throughout: nothing
was written to Steam, the registry or SAV's data.

### It was a power-off, not a hybrid shutdown

Fast Startup is **enabled** on this machine, so a shutdown from the Start menu
would have been a hibernate of the kernel session, not a cold start. The test
used `shutdown /s`, which does a full shutdown unless `/hybrid` is passed, and
the event log was read afterwards rather than trusted:

| Evidence | Value |
|---|---|
| Event 1074 | 2026-12-17 19:45:01, `shutdown.exe`, type `shutdown` |
| Kernel-Power 109 (power-off) | 19:45:25 |
| Event 6008 (unexpected shutdown) | none |
| Kernel-Boot 27, boot type | **0x0 -- cold boot**, 2026-12-18 09:22:51 |

Off for about thirteen and a half hours.

### What came back

Read independently of SAV with `tools/Read-SavLiveState.ps1` and
`tools/Probe-OfflineIdentity.ps1`:

| Check | Result |
|---|---|
| `steam.exe` | running, started 09:38:30 |
| `ActiveUser` | `acct-G`, recorded pid **alive**, one distinct reading over a 6 s dwell |
| `loginusers.vdf` Timestamp for `acct-A` | 09:38:32 -- two seconds after Steam started |
| `WantsOfflineMode` | unchanged: three accounts offline, three online |
| SAV data | `accounts.db` last written 2026-12-16; `errors.log` last written 2026-12-12 |

`acct-G` is the AccountID of `acct-A`. Two seconds from process start to the
login being recorded is Steam using the remembered session -- no password was
typed in that time. The session survived the power-off with SAV playing no
part in it, which is the point: SAV leaves the session to Steam.

Then SAV 1.0.0 was opened for the first time since the boot. Its banner read
**Active -- Online** on `acct-A`, with last login 09:38 -- the same account
the registry reports with a live pid. The three offline-mode accounts showed
"Starts Offline", the others "Remembered"; no preference had been changed.

### What this does not cover

The account signed in after the boot is an online one. The offline case
across a cold start was covered on 2026-12-16 by a Windows **restart**, which
never uses Fast Startup and so is a full kernel boot as well; what a power-off
adds is the power being removed, which cannot change anything on disk. That
is an argument, not a measurement, and it is labelled as one.

## Round 12 -- a seventh account, added through the official client (2026-12-18)

Run against the INSTALLED 1.0.0. The user added the account themselves in Steam's
own sign-in window and entered their own credentials there; SAV and this
session saw no password and no Guard code. Both switches below were
authorised by the user for this session, in their words: "Yes, proceed with both
real switches."

### SAV listed it -- but after a full refresh, not on its own (CORRECTED)

This section first said SAV "saw it without being told". That was wrong.
Reading the code during round 13 showed that the 5-second poll
(`RefreshActiveOnly`) only updates accounts already in the list; a new account
is added only by a full `Refresh()`, which runs at startup, after a switch, on
the Refresh button, when the tray menu opens, after the Add Account wizard and
from Diagnostics -- never on a timer. This session clicked nothing in SAV
between the sign-in and the screenshot, so one of those triggers fired
unobserved. Which one is not known yet. The eighth account, below, did not
appear at all until refreshed.

Before: six accounts in `loginusers.vdf`, SAV at 9 total / 3 remembered.
After the user signed in, and after a full refresh whose trigger was not observed:

| | Before | After |
|---|---|---|
| Accounts in `loginusers.vdf` | 6 | **7** -- `acct-M` new, `userdata` folder created 09:53:04 |
| SAV Total Accounts | 9 | **10** |
| SAV Remembered by Steam | 3 | **4** |
| SAV banner | `acct-A` Active -- Online | **`acct-M` Active -- Online**, last login 09:53 |
| Registry `ActiveUser` | `acct-G` | `acct-N` (the AccountID of `acct-M`), pid alive |

### Switched away from it, and back to it

Both switches by SAV's own Switch button on the card. Each was checked twice:
SAV's verdict, and an independent registry read with `tools/Read-SavLiveState.ps1`
(live pid, one distinct reading over a 6 s dwell).

| # | From -> to | SAV verdict | Registry after | Steam started | Login recorded |
|---|---|---|---|---|---|
| 1 | `acct-M` -> `acct-A` | **Verified**, 9 s | `acct-G`, pid 3604 alive | 09:57:09 | 09:57:11 |
| 2 | `acct-A` -> `acct-M` | **Verified**, 9 s | `acct-N`, pid 28076 alive | 09:58:01 | 09:58:03 |

No password or Steam Guard prompt in either. The evidence is the registry,
not a glance at the screen: a Steam waiting at a sign-in prompt never sets
`ActiveUser`, and here it was set to the requested account with the login
recorded two seconds after the process started.

### Everything else stayed as it was

After both switches all seven accounts are still in `loginusers.vdf`.
`WantsOfflineMode` is 1 on the same three accounts as before the session
(`acct-C`, `acct-F`, `acct-D`) and 0 on the other four. SAV's "Need
Authentication" count stayed 0 throughout. `errors.log` was not written.

What this does **not** show: the five accounts not switched to today were not
signed in to, so "their remembered sessions are preserved" rests on Steam
still listing them and SAV still classing them Remembered or Starts Offline --
not on a sign-in. SAV wrote only `AutoLoginUser` and `RememberPassword`,
which is the whole of its write surface (audit of 2026-12-17), so it had no
way to remove another account's session.

## Round 13 -- an eighth account, and a discovery gap (2026-12-18)

Installed 1.0.0, SAV left running since the seventh-account switches. The user
added the eighth account in Steam's own sign-in window.

### Observed before anything in SAV was touched

| Time | Steam (registry, `loginusers.vdf`) | SAV |
|---|---|---|
| 10:01:19 | new `steam.exe` (pid 25288) -- Steam's own restart for Add account | |
| 10:01:43 | `acct-O` login recorded; 8 accounts in `loginusers.vdf` | |
| ~10:02 | `ActiveUser` `acct-P` (the AccountID of `acct-O`), pid alive | 10 accounts, **no active account shown** |
| ~10:03 | unchanged | unchanged -- 10 accounts, no banner |
| 10:04:49 | unchanged | unchanged |

Three minutes of the 5-second poll did not add the account, and because the
active account is not in the list, SAV showed no active account at all while
Steam was signed in. It claimed nothing false -- no other account was painted
active -- but it was stale, with nothing on screen saying so.

### Why

`ShellViewModel.RefreshActiveOnly` re-applies the live signals to the rows it
already has. Discovery of a newly remembered account lives only in `Refresh()`,
whose triggers are listed in the round 12 correction above. The single-instance
"show yourself" message calls `ShowWindow()` only, and does not refresh either.

### The seventh account's discovery stays unexplained

The user confirmed they did nothing in SAV between adding the seventh account and
reporting it. SAV's process had run continuously since 09:42:48, so it was not
a startup refresh, and every caller of `Refresh()` was enumerated: startup, the
end of a switch, the Refresh button, the tray menu, the Add Account wizard,
Diagnostics, and the re-key. None runs on a timer, and no property-change hook
calls it. The cause is not known, and this record does not guess at one. The
fix below makes the question moot for users, but not for the record.

### The fix

`SAV.Core/AccountDiscovery.HasUnlistedAccount` decides, and the poll only asks:
when Steam now remembers an AccountID that the list was not built from, the
poll runs a full `Refresh()` instead of re-colouring rows. Only **additions**
count -- a torn or failed read of `loginusers.vdf` can drop identifiers but
cannot invent one -- and a read that reports `AccountListError` is ignored.
The comparison is against the IDs the last refresh read, not against the rows,
so an account that never becomes a row cannot make every poll rebuild.

Ten new tests: six for the rule, four driving the real view model's poll
through `ShellHarness`. Both halves were revert-checked: feeding the rule an
empty list turns the two "it appears" tests red; feeding it an empty listed
set turns the two "it does not rebuild" tests red.

### A second defect found on the way: the tree could not run its own tests

The release package build ran `publish -r win-x64`, which wrote a
`net10.0/win-x64` section into every `src` lock file, and those were committed
in `e0e1717`. `build.ps1 test` restores in locked mode, which then refused
every project with NU1004. The 505-test run predates that commit, so no test
had run on the committed tree since -- and `SAV_v1.0.0_Source.zip` shipped the
same lock files. The commit `78483bb` said `dotnet test` "takes it back out";
under locked mode it does not, it refuses. The test projects' lock files also
still pinned the project references at `[0.9.0, )`.

Fixed by declaring `<RuntimeIdentifiers>win-x64</RuntimeIdentifiers>` in
`Directory.Build.props`, which affects restore only, and regenerating the lock
files once. The only changes were RID sections for the three test projects and
their project references moving to 1.0.0; no package version moved (SQLite
stays at the already-pinned 3.53.4).

### A third packaging defect: the source zip was missing files

Checked in the other direction from before -- not "nothing extra" but
"nothing missing" -- `SAV_v1.0.0_Source.zip` lacked `LICENSE`, `nuget.config`
(the package-signature trust policy every restore depends on) and
`installer/SAV_Setup.nsi`, because it was staged from a hand-kept list of
paths. It is now staged from `git ls-files`, and the packager refuses a dirty
tree, since the executable's version names a commit the zip claims to be.
Tested live: with `package.ps1` itself uncommitted, the packager stopped,
named the file and rebuilt nothing.

### Everything re-run on the rebuilt installer

The fix changes product code, so every installer test was run again against
the new `SAV_v1.0.0_Setup.exe`, SHA-256
`5e653c6e402bf3310f60ed7e7f712c64658283bf7e437ea54d5195c20735807e`, whose
executable reports `1.0.0+7c20698c...` -- a commit that exists. This
supersedes the round 10 table's binary.

| Test | Result |
|---|---|
| `build.ps1 test`, run AFTER the package build | 515 passed, tree still clean |
| Recovery grid | 1,152 rows, 0 failures, 0 hollow passes, counters on baseline |
| `sha256sum -c` on `SHA256SUMS.txt` as shipped | four OK, exit 0, no CR in the file |
| `Source.zip` against `git ls-files` | 194 of 194, nothing extra, nothing missing, no content differing from HEAD |
| Upgrade while the old SAV ran | exit 2, executable unchanged |
| Upgrade over the real install | exit 0, 422 files, data and `settings.json` byte-identical, Documents 35 -> 35, Steam root 83 -> 83 |
| Upgrade while the new SAV ran | exit 2, executable untouched |
| Foreign folder (11 files) | exit 2, all 11 untouched |
| Stranger's files in SAV's folder at uninstall | all six kept, all 422 of SAV's removed |
| Uninstall of the real install | folder removed, data byte-identical, Steam files and key intact, registry and Start menu cleaned |
| Install into Documents / profile root | exit 2 / exit 2, nothing written |
| Clean install | exit 0, 422 files, owner mark, uninstall entry 1.0.0, Start menu |
| Three launches | one process |
| Read-back | schema 2; 4 aliases and 1 group encrypted, 0 in the clear, all decrypt; 4 of 4 `alias_key` are 64-hex HMACs |

Every process stopped during this run was stopped by the pid this session
started it with; the canary script no longer kills SAV processes by name.

The fixed build, launched after the battery, listed 11 accounts with the
eighth, `acct-O`, as Active -- Online. That is the startup refresh and proves
nothing about the poll fix on its own; the fix is proven by the four desktop
tests above.

### The eighth account switched both ways, on the fixed build

Authorised by the user for this session ("Yes, run both"). Same method as round
12: SAV's own Switch button, then an independent registry read.

| # | From -> to | SAV verdict | Registry after | Steam started | Login recorded |
|---|---|---|---|---|---|
| 1 | `acct-O` -> `acct-A` | **Verified**, 8 s | `acct-G`, pid 9780 alive | 10:35:04 | 10:35:06 |
| 2 | `acct-A` -> `acct-O` | **Verified**, 8 s | `acct-P`, pid 17180 alive | 10:36:03 | 10:36:05 |

No prompt in either. Eight accounts in `loginusers.vdf` afterwards, the same
three with `WantsOfflineMode=1`, `errors.log` unwritten.

## Round 14 -- the fix, observed live (2026-12-18)

The fixed build had been running since 10:24:17, its last full refresh at
10:36:07 (the end of switch 2). The user then signed one more account in through
Steam's own window. Nothing in SAV was touched.

| Time | Steam | SAV |
|---|---|---|
| 10:38:26 | Steam's own restart for Add account (pid 14092) | |
| 10:38:55 | `acct-Q` login recorded; 9 accounts in `loginusers.vdf`; `ActiveUser` `acct-R`, pid alive | Diagnostics "Last check" **10:38:55** |
| ~10:39 | | `acct-Q` listed first, **Active -- Online**, last login 10:38 |

"Last check" is assigned only inside `Refresh()`, and the last refresh anyone
caused was at 10:36:07, so the 10:38:55 refresh is the poll acting on its own
-- in the same second Steam wrote the login. The page change used to look at
the list does not refresh (`Navigate` only sets `Page`), and "Last check"
still read 10:38:55 after it.

The cards then showed nine Steam accounts plus two Previously Remembered
records, 11 in all -- one fewer Previously Remembered than before, consistent
with the new session pairing with a record SAV already held. The tile row
could not be scrolled into view through the screen-control tool, so the tile
counts themselves were not read; that is said rather than inferred.

## Round 15 -- the released build (2026-12-18)

### Why it was rebuilt twice after round 13's battery

The documents inside the round-13 archives were wrong. The READMEs, user
guides and status page said "0.9.0, not 1.0"; four documents said SAV uses no
DPAPI and the database is not encrypted, false since 2026-12-12 (fixed in
`34cdd3c`); and four more carried a "Version 0.9.0" header over content that
now describes 1.0.0 (fixed in `9b2a2f1`, with the three FINAL reports marked
historical rather than rewritten). Neither commit changed code: `git diff
--stat 7c20698..9b2a2f1 -- src tests installer tools` is empty. But the
executable records the commit it was built from, so every artifact's bytes
changed each time, and every automated check below was run on the final ones.

Which build each real-account round ran on: rounds 11 (power-off) and 12
(seventh account) on the earlier 1.0.0 install, which lacked only the
discovery fix `c2ffe02`; round 13's switches and round 14 on `7c20698`, whose
code is the code that ships.

### The artifacts

Built from a clean tree at `9b2a2f1` after deleting every `bin` and `obj`;
tagged `v1.0.0` (local -- this repository has no remote). `SHA256SUMS.txt`,
generated 2026-12-18 07:57:21 UTC, re-checked from the file as written with
`sha256sum -c`: four OK, exit 0, no CR bytes.

| File | SHA-256 |
|---|---|
| `SAV_v1.0.0_Documentation.zip` | `09cd474f55e2ffd31ae226374714cf06d7db14d32a8588124fe9c031d91b7a60` |
| `SAV_v1.0.0_Portable_win-x64.zip` | `842388aea837c2e309d9090b2a93aafbde4522b681198e471515759ad17d5719` |
| `SAV_v1.0.0_Setup.exe` | `0de4713f3f699b1ece0ea1c7073d9e0bd3875aeb344426e1510e1101d1148413` |
| `SAV_v1.0.0_Source.zip` | `d83794cb4d8f856d1f956f5c0abbedb603745e790ff2051d99b343980f55c8d2` |

Not code-signed. The NSIS binaries matched their locally recorded hashes;
those hashes were recorded here, not verified against an upstream source.

| Check | Result |
|---|---|
| Executable version, installed | `1.0.0+9b2a2f17ae01...`, the build commit |
| `Source.zip` against `git ls-files` | 194 of 194, none missing, none extra, none differing |
| Unit and desktop tests after packaging | 515 pass (455 + 60), tree still clean |
| `prototype\Run-Tests.ps1` | 46 pass |
| `dotnet list package --vulnerable --include-transitive` | nothing vulnerable in any project, the grid included |
| Upgrade while the previous build runs | exit 2, executable unchanged |
| Upgrade over the installed build | exit 0, 422 files; account data and `settings.json` byte-identical; Documents 35 -> 35, Steam root 83 -> 83 |
| Upgrade while the new build runs | exit 2, executable untouched |
| Install into a folder that belongs to someone else | exit 2, all 11 files untouched |
| Uninstall with the user's own files in SAV's folder | all six kept |
| Uninstall | folder removed, account data identical, Steam's files and key intact, SAV's registry entries gone |
| Install into Documents / the profile root | exit 2, nothing written |
| Clean install | 422 files, uninstall entry 1.0.0, Start menu entry |
| Three launches | one process |
| Database read back | schema 2, 4 records; 4/4 aliases and 1/1 group encrypted and decrypting; 4/4 `alias_key` a 64-hex HMAC |
| Installed tree against the scanned portable tree | 420 of 420 identical by SHA-256; installed adds only `Uninstall.exe` and the `.sav-install` owner mark |

Processes stopped, all started by these tests and each by pid after checking
its path and start time: 30660, 29244, 5560, 2028. The single-instance test's
last copy (pid 19640) was left running as the user's own SAV.

### Privacy sweep of the archives as shipped

All three zips extracted and searched in the user's own shell, so that Steam's
live files were the source of the names:

- The identifier guard with `-AllFiles` on each: clean.
- Every byte of all 659 extracted files, as UTF-8 and as UTF-16LE,
  case-insensitive, for every account and persona name in `loginusers.vdf`,
  every key in `config.vdf`'s `Accounts` block, all nine SteamID64s and
  AccountIDs, the machine name, the Windows user name and the profile path:
  **no hit**, except one account name matching inside
  `Microsoft.Windows.SDK.NET.dll`, Microsoft's own library as restored from
  NuGet -- a chance substring, not data from this machine.
- The two Previously Remembered account names, which exist only in SAV's
  database: in no file.
- No database, settings file, log, `demo.db`, `__pycache__` or scratch file.
- `Setup.exe` is compressed, so its bytes cannot be searched. What it
  installs was checked instead: file for file, the portable tree searched
  above (last row of the table).
- At that point the user's first name was in 30 documents and their install
  path in 3. Both were removed at the user's request afterwards (round 16).

The 13 screenshots were re-rendered from `--mock` and re-confirmed synthetic in
`0f4f09f` on 2026-12-17 and are unchanged since; `screenshot-01` was opened
again today and reads v1.0.0, with the synthetic Steam ID (the epoch plus
10001) and demo names.

## Round 16 -- the owner's name and path removed, and the final rebuild (2026-12-18)

Round 15's sweep found the user's first name in 30 shipped documents and their
install path in 3. At the user's request both were removed from every tracked
file in `4a91003` -- "the user", with they/them, and "the user's install
folder" -- and `LICENSE` now names "Steam Account Vault contributors". No code
changed; one test fixture's alias string changed, and the suite still passes.
**This supersedes round 15's artifacts and hashes.** The name remains in the
git history, which does not ship: `Source.zip` is built from the tracked files
at one commit, and this repository has no remote.

Built from a clean tree at `4a91003` after deleting every `bin` and `obj`;
tag `v1.0.0` moved there (local only). `SHA256SUMS.txt`, generated
2026-12-18 08:10:03 UTC, re-checked with `sha256sum -c` from the file as
written: four OK, exit 0, no CR bytes.

| File | SHA-256 |
|---|---|
| `SAV_v1.0.0_Documentation.zip` | `23a8ef774ea7ee079ca0da61fa7dda22f75f6c07163f75bf801a0060f4aff289` |
| `SAV_v1.0.0_Portable_win-x64.zip` | `75a51324fbe4d4f37b6f7682a6cbf2962076f419e0b6b16c600dc9b38000e80e` |
| `SAV_v1.0.0_Setup.exe` | `a0500a7835f375f4fef28f89b527e41ab6f98225465804bd3a9c3440bf96aa23` |
| `SAV_v1.0.0_Source.zip` | `d6db6992249fba4ae49f3cd10d23be999411eb9bee9618a0f8485a3e83aaded2` |

Every check in round 15's table was run again on these files, with the same
result: executable version `1.0.0+4a9100327566...`; `Source.zip` 194 of 194
against `git ls-files`; 515 tests pass after packaging with the tree clean;
upgrade refused while either build runs; upgrade over the install keeps the
account data and `settings.json` byte-identical; both folder-ownership
canaries; uninstall keeps the data and the user's own files and leaves Steam
intact; Documents and profile-root installs refused; clean install; one
process from three launches; 4/4 aliases and 1/1 group encrypted and
decrypting; installed tree 420 of 420 identical to the scanned portable tree.
Processes stopped, each started by these tests and checked by path and start
time: 19640, 11816. The last single-instance copy, pid 30480, was left
running as the user's SAV.

The sweep, same method as round 15: the guard is clean on all three archives;
no Steam account or persona name, SteamID64, AccountID, machine name, Windows
user name, profile path or install path in any byte of any extracted file;
no forbidden file. The first name now appears only as a chance substring in
two Microsoft binaries, both with a valid Microsoft Authenticode signature:
an API member name in `Microsoft.Windows.SDK.NET.dll`, and the Polish word for
"validation" in `pl\PresentationFramework.resources.dll`. The one account
name matching inside `Microsoft.Windows.SDK.NET.dll` is unchanged from
round 15.

## Investigation -- "two accounts became Previously Remembered" (2026-12-18)

**Read-only.** Nothing in Steam, the registry, SAV's database or its backups
was modified; no switch was made and no sign-in requested. Session-cache
*values* were not read -- only key names, matched against a CRC of each known
login name. Accounts are last-4 handles.

**The report.** After 1.0.0, with nine accounts in Steam, SAV showed two
records as Previously Remembered, and the user understood that adding
accounts had caused Steam to drop two remembered sessions -- the problem SAV
was built to avoid.

| Question | Finding |
|---|---|
| Did Steam lose a session? | **No.** `loginusers.vdf` lists 9 accounts, all 9 are in `config.vdf`'s account map with `RememberPassword=1`, and **all 9 have their session key in `local.vdf`'s cache.** The cache holds 10 keys; the tenth belongs to no listed account (the 2026-12-02 incident in `ROOT_CAUSE_ANALYSIS.md` §3, an account that never completed a sign-in) |
| Did adding accounts evict older ones? | **No.** Steam's own older copies of its list (`loginusers.vdf_last` / `_temp`, 2026-12-08) hold 6 accounts; all 6 are still listed. Steam's logs mention 10 accounts in total; the only one not listed now is the 12-02 account above |
| What are the two rows? | Two of three records imported by hand on 2026-12-13 from the 0.3-0.5 previews' `catalog.json` (the third is archived, so hidden). That file stores `{id, alias, group, favorite, archived}` and **no account name or SteamID**, so the records never named a Steam account. All three were created in the same second and never updated since; every backup since 12-14 holds them unchanged |
| When did they become Previously Remembered? | **On import.** Round 4 above (2026-12-14, before the 7th-9th accounts existed) already reads "Previously Remembered 3 -- the three imported records, which match no Steam session" |
| Is SAV misclassifying? | **Yes, by wording.** 1.0.0 called every record Steam does not list Previously Remembered, including records that never named an account; and "Total Accounts" counted rows, so 9 Steam accounts + 3 labels read as 12 |
| Could switching or discovery cause eviction? | **No.** SAV writes only `AutoLoginUser` and `RememberPassword`; discovery only reads |
| Steam's remembered-account limit? | No figure from Valve found. One third-party tool asserts a "handful" with no number or source. Nine observed here, none dropped |
| Could it spread? | The mislabel affects only records with no identity, and there are exactly three. A real Previously Remembered still needs Steam itself to stop listing an account |

One of the three aliases overlaps the login name of `acct-G` (which has its
own record), so it is probably the user's early label for that account. That
is a suggestion only; nothing was linked or merged.

**Fix, 1.0.1:** a separate **Unlinked** status and tile, Previously
Remembered reserved for records that name an account, and Link / merge /
Delete for unlinked records -- each only on the user's own choice. The user's
three records are untouched by the upgrade; linking, merging or deleting them
is theirs to do in the app.

## 1.0.1 -- upgrade over the user's install, 2026-12-18

Approved by the user ("Yes" to stopping their running SAV and installing 1.0.1
over it). Run from the user's own shell. Release built from `1ac7eb6`, tagged
`v1.0.1`; the `v1.0.0` tag still points at `4a91003` and its four artifacts,
moved to `release\v1.0.0\`, still match their `SHA256SUMS.txt`.

| File | SHA-256 |
|---|---|
| `SAV_v1.0.1_Documentation.zip` | `b8b731f534d208d5778f8134fb76fd0bb508e1db13a364f5e86b4b0581abddff` |
| `SAV_v1.0.1_Portable_win-x64.zip` | `c149ea221fb4db5f217549207cdd68b40042bc64c92e5c7f7f1bcc7ccd652256` |
| `SAV_v1.0.1_Setup.exe` | `9de4d75862e8840a1f4b3b6a44c77d3f0035762998312734e0dfc24d39dbbb53` |
| `SAV_v1.0.1_Source.zip` | `915d7360ea02d27845899d38bb5b08017de0e7bb4b7569ea2be211836ccf4d7c` |

Not code-signed.

| Check | Result |
|---|---|
| `Source.zip` against `git ls-files` | 200 of 200, none missing, none extra |
| Unit and desktop tests after packaging | 562 pass (493 + 69), tree still clean |
| Recovery grid | 1,152 rows, 0 failures, 0 hollow passes |
| Upgrade while 1.0.0 runs | exit 2, executable unchanged |
| Upgrade 1.0.0 -> 1.0.1 | exit 0; `1.0.0+4a91003...` -> `1.0.1+1ac7eb6...`; `DisplayVersion` 1.0.1; 422 files |
| Account data and settings across the upgrade | **byte-for-byte identical** |
| Documents / Steam root | 35 -> 35, 83 -> 83 |
| Installed tree against the released portable zip | 420 of 420 identical; installed adds only `Uninstall.exe` and `.sav-install` |
| Three launches of 1.0.1 | one process; nothing new in `errors.log` |
| Database before the upgrade and with 1.0.1 running | 4 records (1 linked, **3 unlinked**, 1 archived), 10 history rows, schema 2, every alias encrypted; record digest **identical** before and after |
| Upgrade while 1.0.1 runs | exit 2, executable unchanged |
| Steam `AutoLoginUser`, `RememberPassword`, `loginusers.vdf` | unchanged throughout (compared for equality; values not printed) |

The three unlinked rows are the user's three `catalog.json` records. 1.0.1
opened them and changed nothing: no link, merge or delete was made. They now
classify as Unlinked by rule (no account name, no SteamID); that was read
from the data, not observed on screen.

Not re-run, because nothing under `installer/` changed between the two tags
(`git diff v1.0.0 v1.0.1 -- installer` is empty) and the installed tree is the
same 422 files: install into a foreign folder, uninstall keeping the
user's files, uninstall, and clean install. The 1.0.0 results above stand for
them.

Process stopped: pid 30480, the installed 1.0.0 that this project had started
earlier, checked by path and pid. The single 1.0.1 started by the test (pid
18920) was left running as the user's SAV.

### Privacy sweep of the 1.0.1 archives as shipped

Re-run because 1.0.1 ships new documentation and 13 re-rendered screenshots.
All three zips were extracted and searched from the user's own shell, using
Steam's live files to supply the names:

- **Identifier guard with `-AllFiles`:** clean on docs (45 files), source
  (200) and portable (420).
- **Byte scan:** 37 search terms, as UTF-8 and UTF-16LE. The terms were every
  account and persona name in `loginusers.vdf` and `config.vdf`, every
  SteamID64 and AccountID, the machine name, the user name and profile path,
  the user's first name and install path, and the label of their imported
  records. None appears in SAV's own files. The only hits are the same two
  third-party matches explained for 1.0.0 above:
  `Microsoft.Windows.SDK.NET.dll` and `pl\PresentationFramework.resources.dll`.
  Both are byte-identical to their 1.0.0 copies.
- **Forbidden files:** none (no database, settings, log, `catalog.json`, `.git`
  or `__pycache__`).
- **Installed tree against the scanned portable tree:** 420 of 420 identical.
  The install adds only `Uninstall.exe` and `.sav-install`.

## 1.0.2 upgrade on the user's install (2026-12-18)

Run from the user's own shell against the installed build, with the user's
go-ahead to build, package and install 1.0.2.

| Check | Result |
|---|---|
| Upgrade while 1.0.1 runs | exit 2 (refused), executable unchanged |
| Silent upgrade 1.0.1 -> 1.0.2 | exit 0; product version `1.0.2+621be95`; `DisplayVersion` 1.0.2; 422 files |
| Account data and settings | **identical byte for byte** across the upgrade (every file in the data folder hashed before and after) |
| Documents, Steam root | 35 -> 35 and 83 -> 83 entries |
| Installed tree against the released portable zip | 420 of 420 identical; the install adds only `Uninstall.exe` and `.sav-install` |
| Three launches of 1.0.2 | one process; nothing new in `errors.log` |
| Database before the upgrade and with 1.0.2 running | 8 records (8 linked, 0 unlinked, 0 archived), 19 history rows, schema 2, every alias encrypted; record digest (which covers groups, notes, colours and favourites) **identical** before and after |
| Upgrade while 1.0.2 runs | exit 2, executable unchanged |
| Steam `AutoLoginUser`, `RememberPassword`, `loginusers.vdf` | unchanged throughout (compared for equality; values not printed) |

The database had changed since the 1.0.1 upgrade (4 records, 3 of them
unlinked, then; 8 linked records now). That was the user's own work in the
app between the two upgrades; nothing in this session linked, merged or
deleted a record.

Not re-run, because nothing under `installer/` changed between the two tags
and the installed tree is the same 422 files: install into a foreign folder,
uninstall keeping the user's files, uninstall, and clean install. The 1.0.0
results stand for them.

Process stopped: pid 18920, the installed 1.0.1 that this project had started
earlier, checked by path and pid before stopping. The single 1.0.2 started by
the test (pid 9944) was left running as the user's SAV.

### Privacy sweep of the 1.0.2 archives as shipped

Same procedure as 1.0.1, from the user's own shell:

- **Identifier guard with `-AllFiles`:** clean on docs (45 files), source
  (202) and portable (420).
- **Byte scan:** 37 search terms as UTF-8 and UTF-16LE (every account and
  persona name in `loginusers.vdf` and `config.vdf`, every SteamID64 and
  AccountID, machine and user names, profile path, the user's first name,
  install path and record label). None appears in SAV's own files. The only
  hits are the same two third-party files as before,
  `Microsoft.Windows.SDK.NET.dll` and `pl\PresentationFramework.resources.dll`,
  both byte-identical to their 1.0.1 copies.
- **Forbidden files:** none.
- **Installed tree against the scanned portable tree:** 420 of 420 identical.
- **Source zip against `git ls-files`:** 202 entries each way, no difference.

## 1.0.3 before signing: upgrade, switches and Steam restarts (2026-12-21)

Run with the user's approval on the exact installer to be signed (build
`1922f5b`, `SAV_v1.0.3_Setup.exe`, SHA-256 `e817d389...`). The user made every
switch and restart. The file was signed afterwards without being changed. Steam
client build 1797451042. A read-only watcher recorded Steam's own registry values,
processes and login records, last-4 handles only.

| Check | Result |
|---|---|
| Data folder backed up with SAV closed | 25 of 25 files identical |
| Silent upgrade 1.0.2 -> 1.0.3 | exit 0, same folder, 422 of 422 program files match the release |
| Data folder and Steam login settings across the install | unchanged |
| First start: the one-time scrub | completion recorded, integrity check ok, no free pages |
| Records, history and settings after the first start | 9 of 9 records identical in every field, 22 history rows identical, settings identical |

| Step | SAV | Steam's own values |
|---|---|---|
| acct-Q online -> acct-A online | `Completed` | client 20:15:28, active acct-A at 20:15:30 |
| acct-A online -> acct-Q offline | `OfflineSessionVerified` | client 20:16:23, login record 20:16:24, nobody signed in online |
| Steam closed and reopened by hand, offline | not involved | client 20:40:20, acct-Q still selected, new login record 20:40:21 |
| acct-Q offline -> acct-A online | `Completed` | client 20:40:39, active acct-A at 20:40:41 |
| Steam closed and reopened by hand, online | not involved | client 20:41:01, active acct-A at 20:41:03 |

No offline preference changed and no account was dropped. Afterwards all 9
records were still identical, `errors.log` was unchanged, and the history held
the three new switches.

Not exercised for real: cancelling a switch, and a failed registry write. Those
paths are covered by simulation only, and were not provoked on real accounts.

## 1.0.4 before signing: switches and Steam restarts (2026-12-25)

Run with the user's approval on the portable 1.0.4 of public commit `3bbe693`
(program file SHA-256 `093773c0...`), on the user's real SAV data, after a backup.
The user made every click. A read-only watcher recorded Steam's own registry
values, processes and login records. Letters stand for accounts: A and B start
online, C starts offline.

| Step | SAV | Steam's own values |
|---|---|---|
| C offline -> A online | `Completed` | client 15:53:33, active A at 15:53:38 |
| A online -> B online | `Completed` | client 15:53:57, active B at 15:53:59 |
| Steam closed and reopened by hand, online | not involved | client 15:54:46, active B at 15:54:48 |
| B online -> C offline | `OfflineSessionVerified` | client 15:55:12, login record 15:55:13, nobody signed in online |
| Steam closed and reopened by hand, offline | not involved | client 15:55:34, new login record 15:55:36 |

All 9 records, the settings and the 28 older history rows were identical to the
backup afterwards, and the history held the three new switches. The row of the
first one names no account, because account A has no saved record in SAV.

**That build was not the final one.** After it, an independent review led to
changes in the installer and uninstaller, in how settings are saved, in the name
given to one backup file (now made in one place, the same as before) and in the
tests. Nothing that switches accounts, reads Steam or verifies a switch changed,
so the switches were not repeated.

The read-only tests against the real client passed 8 of 8 with Steam closed. With
Steam in an offline session one of them failed: it picked the account in use as
its target. The test was wrong, not SAV; a corrected copy passed 8 of 8. The
correction in the source then failed once, because a game was running and SAV
refuses every switch during a game. With that state added it passed 8 of 8, with
Steam still offline and the game still running. All these states also run on
simulated Steam now (`DryRunCheckTests`).
