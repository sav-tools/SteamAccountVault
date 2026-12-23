# Security

Version 1.0.4 · 2026-12-23 (first written for 0.9.0, 2026-12-07)

## The one-sentence version

SAV writes a **username and an on/off flag** to the registry and starts Steam.
Every secret stays with Steam, because SAV has no code capable of reading one.

---

## What SAV is allowed to touch

| Resource | Access | Why |
|---|---|---|
| `HKCU\Software\Valve\Steam\AutoLoginUser` | **write** | The account name Steam should use next. A username is not a secret. |
| `HKCU\Software\Valve\Steam\RememberPassword` | **write** | A flag telling Steam to use its own saved session. |
| `HKCU\...\ActiveProcess\ActiveUser`, `pid` | read | Who is signed in now. This is the verification signal. |
| `HKCU\Software\Valve\Steam\RunningAppID` | read | Refuse to switch while a game runs. |
| `HKLM\...\Valve\Steam\InstallPath` | read | Locate Steam. |
| `config/loginusers.vdf` | **read only** | Account names, personas, flags and last-login times. **Contains no tokens.** |
| `config/config.vdf` | **read only** | The `Accounts` name→SteamID map, nothing else. |
| `logs/bootstrap_log.txt` | read | The real client build number. |
| `%LOCALAPPDATA%\Steam\local.vdf` | **not opened** | Steam's token cache. Only the PowerShell reference module in `prototype/`, which is not part of the application, counts its entries; it never reads their values. |
| `%LOCALAPPDATA%\SteamAccountVault\` | read/write | SAV's own database and backups. |
| `%LOCALAPPDATA%\SteamAccountVault\updates\` | read/write | Downloaded, verified update packages and the update note (1.0.3+). User and SYSTEM only. |
| `https://api.github.com`, `https://github.com` (+ GitHub's asset hosts) | HTTPS GET | Update check and download, only when asked (1.0.3+). No user data sent. |

## What SAV must never do, and cannot

These are prohibitions from the brief. Each is enforced by the absence of the
capability, not by a runtime check:

- Request or store a Steam password — **there is no password field in the application.**
- Store Steam Guard codes, or disable Steam Guard.
- Extract authentication tokens or cookies. The application never opens the file
  that holds them.
- Read `ssfn*` files. No code path opens them.
- Read Steam process memory, inject code or DLLs, or hook anything.
- Intercept Steam network traffic, or implement any kind of input capture.
- Copy authentication material between devices or Windows users.
- Upload anything. The only network code is the update check (1.0.3+), which
  sends no user data and downloads only what a pinned signing key vouches for;
  see `UPDATE_SECURITY_DESIGN.md`.
- Write `config.vdf`.
- Weaken any Windows security setting.
- Require administrator rights. SAV runs as a normal user.

`AccountRecord`, the type that models a saved account, has **no field capable of
holding a credential**, and a unit test asserts no property name resembles one.
The type system is the first line of this contract.

## Deliberate differences from TcNo Account Switcher

TcNo is the closest comparable tool. SAV diverges in four ways, each for a
reason established by measurement rather than preference:

1. **It does not write `loginusers.vdf`.** Setting the registry values is enough;
   Steam moves its own marker. This removes the whole file-corruption risk class
   from SAV. TcNo rewrites that file on every switch.
2. **It does not write `config.vdf`.** TcNo rewrites it to toggle a setting.
3. **It shuts Steam down gracefully** with `steam.exe -shutdown` and waits for
   every process including helpers. TcNo terminates processes by name; its open
   issue #539 is the resulting race.
4. **It verifies.** TcNo's terminal state is literally
   `launch_requested_login_unverified`.

No TcNo code was copied. It is GPLv3; SAV is MIT.

## Input handling

- **Paths** are validated before use: absolute, local drives only, no UNC, no
  network filesystems.
- **The Steam executable path** comes from the registry, is resolved to a full
  path, and is checked to exist before launch. It is started with
  `UseShellExecute = false` and no user-supplied arguments, so there is no shell
  to inject into.
- **Account labels** reject control characters and Unicode bidirectional
  overrides, which can make one alias render as another in a list the user picks
  from. Duplicate detection normalises Unicode first.
- **`loginusers.vdf`** is **read only, never written**, and is bounded at 32 MB
  so a corrupted or hostile file cannot be pulled whole into memory. The parser
  rejects malformed input and reports the line *number* only, never the line's
  content, because that content reaches `errors.log`.

  > **Correction.** This bullet previously read: "`loginusers.vdf` is bounded in
  > size, and any write is preceded by a byte-identical parse→serialise
  > round-trip and a diff guard. If either fails, SAV refuses to write." Two
  > parts of that were untrue of the application. No size bound existed
  > anywhere in the code — it has now been written, which is why the figure
  > above is quotable. And the round-trip gate and diff guard do not protect
  > any write, because **the application performs no write to this file at
  > all**: live testing proved Steam maintains the `AutoLogin` marker itself,
  > so the write path was dropped. `Vdf.RoundTrips`, `Vdf.Write` and
  > `SetExistingValue` exist and are tested, but have no production caller. The
  > backup-before-write, atomic replace and restore-on-failure belong to the
  > PowerShell prototype's `-WriteLoginUsersMarker` path, which is not part of
  > the shipped application.

## Logs and diagnostics

The diagnostic report is designed to be shared. It contains no password, token,
cookie or full account identifier; accounts appear as the last four digits of
their Steam ID. Masking happens at the export boundary, with a redaction pass as
a backstop, and tests assert both.

Telemetry does not exist. There is nothing to disable.

## Where this falls short

Stated plainly rather than buried:

- **Reviewed, not certified.** Independent reviews read the 1.0.3 source code and
  their findings were fixed (`AUDIT_REPORT_1.0.3.md`). They did not run SAV.
- **No Windows Authenticode signature.** Updates are signed with the project's own
  key; Windows itself shows no publisher. Verify `SHA256SUMS.txt`.
- **The local database is only partly encrypted.** Your names, groups and notes
  are DPAPI-encrypted for your Windows account; Steam's account names and IDs,
  colours, flags and switch history are not. DPAPI protects a copied file, not
  the file from programs running as you. Windows file permissions apply.
- **The app lock is not a security boundary.** It hides the window. It protects
  nothing, because SAV holds nothing worth protecting.
- **Recovery is tested on temporary files only.** Those tests cause real failures,
  such as damaged, locked and missing files, but no failure was provoked on a
  real user's data.

## Dependencies

Five packages in the application: `CommunityToolkit.Mvvm`,
`Microsoft.Extensions.DependencyInjection`, `Microsoft.Data.Sqlite`, `SQLite`
(the native engine, named directly since 1.0.4) and
`System.Security.Cryptography.ProtectedData`. The tests add xUnit and the
Microsoft test SDK. Versions are pinned by lock files; the full list is in
`THIRD_PARTY_NOTICES.md`.

`dotnet list package --vulnerable --include-transitive` is clean across all
projects and **must be re-run after any package change**. `TreatWarningsAsErrors`
promotes NU1903 to a build error on purpose — that is how a real high-severity
transitive CVE was caught during development (GHSA-2m69-gcr7-jv3q, vulnerable
SQLite via `Microsoft.Data.Sqlite 9.0.0`). Note that advisory names **no patched
package**; the fix is the SQLite engine at 3.50.2+. A test therefore asserts the
engine actually loaded, currently **3.55.0**. Keep that test.

**That command is not enough.** It does not look at the .NET runtime inside a
self-contained build or at SQLite's own advisories, and it stayed clean over
1.0.3 while both were out of date. `tools\Test-ShippedDependencies.ps1` checks
the finished build instead, and `tools\package.ps1` stops when it fails. Before
a release, also read https://www.sqlite.org/cves.html and the .NET release
notes, and raise the floors in that script.

## Reporting a problem

Report it privately through the repository's **Security** tab, as the
repository's `SECURITY.md` file describes. Please do not open a public issue or
post working details before it is fixed.
