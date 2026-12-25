# Threat Model

Version 1.0.4 · 2026-12-23 (first written for 0.9.0, 2026-12-07)

## What is being protected

Not much, deliberately. **SAV holds no Steam credentials**, so the usual prize —
account takeover material — is not present. What remains worth protecting:

1. **Steam's own authentication state.** SAV must not corrupt, leak or
   invalidate it.
2. **The user's account list.** Names, aliases and groups are personal data even
   though they are not secrets.
3. **The integrity of Steam's config files**, which SAV reads and never writes.
4. **The program itself.** Since 1.0.3 SAV can download and install a new
   version of itself, so what it accepts as an update matters.

## Assets and where they live

| Asset | Owner | SAV's access |
|---|---|---|
| Steam password, Steam Guard secret | Steam / Valve | **none** |
| Refresh tokens (`ConnectCache`) | Steam | **none** |
| Machine auth (`ssfn*`) | Steam | **none** |
| Remembered account list | Steam | read only |
| Which account is active | Steam (registry) | read |
| Which account Steam starts with (`AutoLoginUser`, `RememberPassword`) | Steam (registry) | read/write; the only two Steam values SAV writes |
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
the user might send on. The account-name map in `config.vdf` is read under the
same limit, and since 1.0.4 a damaged one cannot hold the window. A failed read is surfaced in the UI as an explicit
banner that says the list may be incomplete rather than as an empty list.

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
on disk. It applies to recovery and backups; the SQLite store itself still
relies on the local-drive check alone. The updater refuses its download folder
if that folder, or SAV's data folder above it, is a link.

### A6 — A supply-chain compromise in a dependency
**Capability:** arbitrary code in SAV's process.
**Mitigation:** four packages only; `dotnet list package --vulnerable
--include-transitive` is part of the build; NU1903 is a build **error**. This
caught a real high-severity transitive CVE during development. Every package
version and hash is pinned by a lock file, and test builds, including those on
GitHub, refuse a package that does not match.
Not eliminated — a pinned package can still be malicious, and no SBOM is
published.

### A7 — Valve changing Steam's behaviour
**Not an attacker, but the likeliest cause of breakage.** SAV records the client
build, fails closed on unfamiliar file formats, and reports *unverified* rather
than guessing. The adapter sits behind an interface so it can be replaced
without touching the UI or database.

### A8 — The user's own mistake
**Mitigation:** refuses to switch while a game runs; never force-closes
anything. Nothing done to a record in SAV can affect the Steam account. An
account's record can only be archived, which is reversible. Deleting an
*Unlinked* record cannot be undone, so SAV asks first.

### A9 — A forged, altered or old update
**Capability:** control of the network, or of what the release server answers.
**Mitigation:** an update is accepted only if its description is signed by a key
built into SAV and the download matches the signed name, size and SHA-256;
older releases are refused. **Not mitigated:** hiding a new release from you, a
stolen release key until the pin is replaced, and the first copy you download by
hand, which SAV cannot check for you. The full design and its limits are in
`UPDATE_SECURITY_DESIGN.md`.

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
4. Recovery is exercised against real induced failures on temporary files, but
   never against a damaged **Steam** file — by design SAV does not write Steam's
   files.
5. The independent reviews before 1.0.3 was signed read its source code only. A
   later one also ran the signed 1.0.3 files in a sandbox. None of them is a
   certification.
