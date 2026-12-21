# Threat Model

Version 1.0.0 · 2026-12-18 (first written for 0.9.0, 2026-12-07)

## What is being protected

Not much, deliberately. **SAV holds no Steam credentials**, so the usual prize —
account takeover material — is not present. What remains worth protecting:

1. **Steam's own authentication state.** SAV must not corrupt, leak or
   invalidate it.
2. **The user's account list.** Names, aliases and groups are personal data even
   though they are not secrets.
3. **The integrity of Steam's config files**, which SAV reads and, in an opt-in
   mode, writes.

## Assets and where they live

| Asset | Owner | SAV's access |
|---|---|---|
| Steam password, Steam Guard secret | Steam / Valve | **none** |
| Refresh tokens (`ConnectCache`) | Steam | key count only, values never read |
| Machine auth (`ssfn*`) | Steam | **none** |
| Remembered account list | Steam | read; marker write is opt-in |
| Which account is active | Steam (registry) | read |
| User's labels and groups | SAV | read/write |

## Attackers considered

### A1 — Malware already running as the user
**Capability:** everything the user can do.
**SAV's effect:** none, in either direction. Such malware can read Steam's token
store directly; SAV neither helps nor hinders it. SAV stores no secret that
would increase the loss.
**Not mitigated.** Nothing at this layer can be. Stated rather than pretended.

### A2 — Another user on the same machine
**Capability:** their own Windows account.
**Mitigation:** SAV writes only under `%LOCALAPPDATA%` and `HKCU`, both
per-user. It never copies authentication material between users — explicitly
prohibited, and no code exists to do it.

### A3 — Someone with brief physical access to an unlocked machine
**Capability:** anything the logged-in user could do.
**Partial mitigation:** the app lock hides the window. **This is not a security
boundary** and the UI says so; an attacker can simply open Steam. Windows
lock is the real control.

### A4 — A malicious or corrupted `loginusers.vdf`
**Capability:** malformed input to SAV's parser.

**Mitigation, in the application:** the file is **read and never written**, so
every write-side hazard is absent rather than mitigated. Reads are bounded at
32 MB (`WindowsSteamAdapter.MaxSteamFileBytes`), checked on the open handle so
the file cannot be swapped for a larger one after the check. The parser rejects
malformed input and reports the offending line *number* only — never its
content, which would otherwise travel into `errors.log` and a diagnostic report
the user might send on. A failed read is surfaced in the UI as an explicit
"list may be incomplete" banner rather than as an empty list.

**Not in the application:** the round-trip gate, diff guard, backup before
write, atomic replace and restore on failure. These protect the PowerShell
prototype's `-WriteLoginUsersMarker` path only. `Vdf.RoundTrips`, `Vdf.Write`
and `SetExistingValue` are implemented and tested in C# but have no production
caller, because live testing showed Steam maintains the `AutoLogin` marker
itself and the write was dropped.

> **Correction.** This entry previously listed all of the above as mitigations
> in one sentence, with "The default path does not write this file at all"
> appended at the end. Everything before that clause was describing a code path
> that does not run, and the size bound did not exist at all until it was
> written for this revision.

### A5 — A hostile path (symlink, UNC, network share)
**Mitigation:** database paths must be absolute and on a local fixed or
removable drive; UNC is refused. **Reparse-point rejection is now implemented**
in `SAV.Recovery`: it refuses a path whose file *or any parent directory* is a
symbolic link, junction or mount point, and tests verify this against real links
on disk. It applies to the recovery path; the SQLite store itself still relies
on the local-drive check alone.

### A6 — A supply-chain compromise in a dependency
**Capability:** arbitrary code in SAV's process.
**Mitigation:** four packages only; `dotnet list package --vulnerable
--include-transitive` is part of the build; NU1903 is a build **error**. This
caught a real high-severity transitive CVE during development. Not eliminated —
no lockfile pinning or SBOM yet.

### A7 — Valve changing Steam's behaviour
**Not an attacker, but the likeliest cause of breakage.** SAV records the client
build, fails closed on unfamiliar file formats, and reports *unverified* rather
than guessing. The adapter sits behind an interface so it can be replaced
without touching the UI or database.

### A8 — The user's own mistake
**Mitigation:** refuses to switch while a game runs; never force-closes
anything; removing an account from SAV cannot affect Steam; destructive actions
are reversible by simply signing in to Steam again.

## Explicit non-goals

- **Protecting against a compromised OS or an administrator.** Out of scope.
- **Protecting SAV's database from your own Windows account.** Names, groups
  and notes are DPAPI-encrypted, which stops a copied file being read under
  another account or on another computer. Anything running as you can decrypt
  them exactly as SAV does; that is outside what DPAPI, or SAV, can prevent.
- **Preventing Valve from revoking sessions.** Expected behaviour, handled by
  reporting *authentication required* honestly.
- **Multi-device sync.** Copying authentication material between devices is
  explicitly prohibited.

## Residual risk, stated plainly

1. Any code running as the user can read Steam's tokens; SAV changes nothing
   about that.
2. The app lock provides no real protection and should not be relied on.
3. The SQLite store checks for local drives but does not yet reject reparse
   points; only the recovery path does (A5).
4. Recovery is now exercised against real induced failures on real files, but
   never against a damaged **Steam** file — by design SAV does not write Steam's
   files on the default path.
5. There has been no independent security review.
