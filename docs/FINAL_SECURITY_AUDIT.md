# Final Security Audit

Version 0.9.0 · 2026-12-07

> **Historical.** Written for 0.9.0 on 2026-12-07 and kept as it was. For
> 1.0.0 see `CHANGELOG.md`, `docs/KNOWN_LIMITATIONS.md` and
> `docs/REAL_TEST_RESULTS.md`.
Auditor: Claude (Opus 5) — **the same author who wrote the code**. This is a
self-audit. Its value is that every claim below is checkable; its limit is that
no independent reviewer has looked at it. That limit is real and is restated at
the end.

---

## Method

Each prohibition from the brief was checked three ways:

1. **Absence of capability** — is there any code that *could* do the forbidden
   thing? Verified by searching the whole source tree.
2. **Structural impossibility** — does the type system prevent it?
3. **Test** — is there an assertion that fails if someone adds it later?

A control that depends only on a runtime `if` is weaker than one where the
capability does not exist. Where possible this codebase uses the latter.

---

## The prohibitions, one by one

| # | Prohibition | Verdict | Evidence |
|---|---|---|---|
| 1 | Request Steam passwords through its own interface | **Pass** | No password field, box or prompt exists in any view. The add-account wizard explicitly has none and says so. |
| 2 | Store Steam passwords | **Pass** | `AccountRecord` has no field able to hold one; a test asserts no property name contains password/token/secret/cookie/credential/guard/totp. The SQLite schema has no such column. |
| 3 | Store Steam Guard codes | **Pass** | Same as above. No 2FA code enters the process at any point. |
| 4 | Extract authentication tokens or session cookies | **Pass** | `ConnectCache` is opened only to **count keys**; values are never read into a variable. Search for `ConnectCache` returns one call site. |
| 5 | Extract secrets from Steam process memory | **Pass** | No process-memory API is referenced anywhere. No `ReadProcessMemory`, no debugger APIs. |
| 6 | Copy authentication credentials between devices | **Pass** | No credential exists to copy. The only network code (the 1.0.3 update check) sends a fixed request with no user data; see UPDATE_SECURITY_DESIGN.md. |
| 7 | Transfer authentication data to another Windows user | **Pass** | All writes are under `HKCU` and `%LOCALAPPDATA%`, both per-user. |
| 8 | Disable Steam Guard | **Pass** | No code writes any Steam Guard setting. |
| 9 | Bypass authentication | **Pass** | SAV cannot authenticate; it asks Steam to, and reports what Steam did. `AuthenticationRequired` is a normal outcome, not an error to route around. |
| 10 | Process or DLL injection | **Pass** | No `CreateRemoteThread`, no `SetWindowsHookEx`, no injection of any kind. The only P/Invokes are `Shell_NotifyIcon`, `RegisterWindowMessage`, `LoadIcon`, `SetForegroundWindow`, `GetSystemMetrics`, `CopyIcon`. |
| 11 | Intercept Steam network communications | **Pass** | No sockets, proxy or packet capture. The one HTTP client (1.0.3 updater) talks only to GitHub over HTTPS and never touches Steam's traffic. |
| 12 | Keylogging | **Pass** | No global hooks, no raw input registration. |
| 13 | Upload private account data | **Pass** | The updater only performs GETs with a fixed User-Agent; no request body, no account data (1.0.3). |
| 14 | Authentication secrets in logs or crash reports | **Pass** | No secret exists to leak: SAV holds no password, token or cookie. For *identifiers*, the report masks at the source and a narrow backstop replaces full SteamID64s and the AccountIDs SAV is told about. Tests assert no full SteamID64, no AccountID and no account name reaches the output. **See the note below on what the backstop cannot do.** |
| 15 | Send sensitive files to cloud AI agents | **Pass** | No file content was transmitted during development. Research subagents received only public URLs and questions. Account identifiers were masked in every document and a pre-commit hook enforces it. |
| 16 | Modify Windows security settings | **Pass** | SAV writes two registry values, both under `HKCU\Software\Valve\Steam`. Nothing security-related. |

### Note on control 14 — the limit of the redaction backstop

Added after a later audit pointed out that "with a redaction backstop" read as
a stronger claim than the code supports.

`DiagnosticReport.Redact` replaces two things: full SteamID64s, which have an
unmistakable shape, and the specific AccountIDs the caller hands it. **It cannot
remove an account name, a persona name, an alias or a group**, because those are
arbitrary strings with no recognisable form. Widening it is not the answer: an
earlier version blanked any 9–10 digit run as a possible AccountID and destroyed
the Steam client build number, which is precisely what a diagnostic report
exists to show.

So user-supplied labels are kept out of shared artefacts at the source instead
of scrubbed out of them afterwards:

- The report is composed field by field and never writes a name or an alias.
- `InvalidDataException` is the one type SAV throws with a user label inside the
  message ("the alias 'X' is already in use"). That text is right for the dialog
  and wrong for a file, so `errors.log` records the exception type and withholds
  the message.
- The VDF parser reports a malformed **line number** and never the line, since
  the line comes from `loginusers.vdf`.
- `ErrorLog.Tail` redacts again on the way out, and is now handed the session's
  known AccountIDs — without them it recognised only full SteamID64s, so a bare
  32-bit AccountID in an older log line reached the report untouched.

What remains, stated rather than buried: text the user types into a record's
**notes** field is their own, and SAV has no way to recognise it as sensitive.
It is never placed in a report, but it is not redacted either.

## Positive controls

- **Least privilege.** No manifest requests elevation; the app runs as a normal
  user and has never needed admin rights.
- **Executable path validation.** Steam's path comes from the registry, is
  resolved to a full path, checked to exist, and launched with
  `UseShellExecute = false` and no user-supplied arguments — so there is no
  shell for an injection to target.
- **Path traversal.** Database paths must be absolute and on a local fixed or
  removable drive; UNC paths are refused. `SAV.Recovery` additionally refuses a
  path whose file or any parent directory is a reparse point.
- **Input validation.** Account labels reject control characters and Unicode
  bidirectional overrides — the latter can make one alias render as another in a
  list the user picks accounts from. Duplicate detection normalises Unicode first.
- **Fail closed.** Any write to `loginusers.vdf` requires a byte-identical
  parse→serialise round-trip and a diff guard limiting changes to marker lines.
  Either failing aborts the write.
- **Never report unverified success.** `VerifiedActive` is true only on an exact
  identity match. This is the single most important behavioural control, and the
  main difference from the tool it replaces.
- **Telemetry.** Absent, not merely disabled.

## Findings raised and fixed during development

| ID | Severity | Finding | Resolution |
|---|---|---|---|
| B14 | **High** | `Microsoft.Data.Sqlite 9.0.0` pulled `SQLitePCLRaw.lib.e_sqlite3 2.1.10`, covered by GHSA-2m69-gcr7-jv3q / CVE-2025-6965 (numeric truncation → memory corruption). | Upgraded to `Microsoft.Data.Sqlite 11.0.0`. Critically, the advisory names **no patched package** — the fix is the SQLite *engine* at 3.50.2+ — so a test asserts the engine actually loaded. Currently **3.53.4**. |
| B6 | Medium | Raw AccountIDs were committed while the commit message asserted none were present. | A manual grep was not a control. Replaced with `Check-NoIdentifiers.ps1`, installed as a `pre-commit` hook. Two holes in the first version (it scanned only tracked files, and `\b` does not match between a digit and a C# suffix letter) were found and closed; a scan of all reachable commits confirms no real identifier remains in history. |
| B5 | Medium | The masking function returned `w****1`, disclosing length plus first and last character — and **collided between two different real accounts** on the test machine. | Replaced with opaque hash labels. |
| B13 | Medium | The diagnostic redaction pass removed *any* 9–10 digit run, which destroyed the Steam client build number — the field the report exists to show. | Narrowed to unambiguous SteamID64s plus caller-named AccountIDs. A blunt rule that corrupts the report is worse than no backstop. |
| B15 | Medium | `RecoveryEngine` quarantine filenames collided within one second, so a second restore failed silently. | Uniquifier added; regression test. |

That three of these are about **my own leakage of identifiers rather than about
Steam** is worth noting: the hardest part of this codebase's privacy posture was
not the Steam integration, which holds no secrets, but the diagnostics and
documentation around it.

## Dependency position

Four runtime packages. `dotnet list package --vulnerable --include-transitive`
is clean across all projects. `TreatWarningsAsErrors` promotes NU1903 to a build
error deliberately — that is how B14 surfaced instead of scrolling past.

No SBOM, and no lockfile pinning. A future supply-chain compromise in a
dependency would not be caught by anything here except a later scan.

## What this audit does **not** establish

1. **No independent review.** One author wrote and audited this.
2. **No penetration testing**, no fuzzing of the VDF parser, no static analysis
   beyond compiler warnings-as-errors.
3. **No binary analysis.** The shipped build has not been examined as a binary.
4. **Nothing is code-signed.**
5. **One machine.** All runtime evidence comes from a single Windows 11 PC with
   one Steam build.
6. **Steam's behaviour is observed, not contracted.** Valve can change it.

## Conclusion

Every prohibition in the brief is satisfied, and most are satisfied structurally
rather than by a check that could be removed. The genuine residual risks are the
absence of independent review, the absence of code signing, and a single-machine
evidence base — not any capability in the code to mishandle a credential, since
no such capability exists.
