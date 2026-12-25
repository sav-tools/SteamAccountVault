# Steam Account Vault (SAV)

[العربية](README_AR.md)

Manage many Steam accounts and switch between them using **Steam's own
remembered sessions** — no passwords, no tokens, no Steam Guard codes.

> **Status: 1.0.4, a security maintenance release.** It updates the .NET
> runtime and the SQLite engine inside SAV and changes no feature. Since 1.0.3
> SAV has signed in-app updates from this project's GitHub releases (see
> [the update design](docs/UPDATE_SECURITY_DESIGN.md)). Account switching is built and verified against the real
> Steam client -- for online and offline accounts, across a Windows restart and
> a full power-off, and with new accounts added through the official client
> while SAV runs. All of it was measured on one machine; what was not verified,
> and the limits that remain, are in [Known limitations](docs/KNOWN_LIMITATIONS.md).
> Updates are signed with this project's own key, but the installer and the
> executable carry **no Windows Authenticode signature** (see
> [the difference](#signed-updates-unsigned-windows-files)): check
> `SHA256SUMS.txt` before you run them.

---

![All Accounts, English](docs/screenshots/main-en.png)

Every screenshot in this repository is rendered by SAV itself from built-in
demo data (`--mock`); none shows a real account. The update card in each of
its states is in [docs/screenshots](docs/screenshots/README.md).

## What it actually does

You sign in to each account **once**, in the official Steam client. From then
on SAV can switch between them: it asks Steam to shut down gracefully, points
Steam at the account you chose, starts Steam again, and then **verifies** which
account really became active.

Measured on a real machine, 2026-12-06: **about 9–10 seconds per switch**, with
no Steam Guard prompt, because Steam reuses its own remembered session.

## What it will never do

SAV has **no password field anywhere**. It cannot store a Steam password, a
Steam Guard code or an authentication token, because there is nowhere in the
application to put one. Specifically it never:

- reads, copies or decrypts Steam's authentication files (`ssfn*`, token caches);
- reads Steam process memory, injects code, or intercepts network traffic;
- writes `config.vdf`, or disables Steam Guard;
- uploads anything, anywhere. Telemetry does not exist in this codebase.

To switch accounts, SAV changes **exactly two values in the Windows registry**,
both under `HKCU\Software\Valve\Steam`:

- `AutoLoginUser` — the account name of the account you chose. A username, not
  a password.
- `RememberPassword` — set to 1. This on/off flag lets Steam use its own
  remembered session; it holds no password.

If a switch stops before Steam is started again, SAV tries to put both values
back, and tells you if it could not. It never writes to Steam's own files. Its
own data stays in its own folder (see [Where your data lives](#where-your-data-lives)),
and the installer registers SAV with Windows like any other program.

## The honest part

**SAV does not show a "Ready" status.** Whether a remembered account still has a
valid session can only be learned by trying — Steam's own logs show tokens being
rejected and cleared with no warning. So accounts are shown as **Remembered**,
**Starts Offline**, **Auth Required** or **Active**, and a switch is
reported as *verified* only when SAV positively identified the account as signed
in. Anything else says so plainly.

Accounts set to start in offline mode are supported as they are -- SAV never
asks you to take one online. Steam reports no signed-in user for an offline
session, so SAV identifies it from Steam's own login record instead, and shows
it as **Active — Offline** only when that record names the account and is
newer than the running Steam client. When it cannot tell, it reports the
switch as **Unverified** rather than claiming success.

---

## Requirements

- Windows 11 (built and tested on 10.0.26300); Windows 10 likely works but is untested.
- The official Steam client.
- Each account signed in through Steam at least once, with "Remember my password" ticked.

## Download and install

Releases are published at https://github.com/sav-tools/SteamAccountVault/releases, each with:

| File | What it is |
|---|---|
| `SAV_v<version>_Setup.exe` | Installer. Installs for your Windows user only, into `%LOCALAPPDATA%\Programs\SteamAccountVault`, without administrator rights. |
| `SAV_v<version>_Portable_win-x64.zip` | The same program, nothing installed. |
| `SAV_v<version>_Source.zip`, `SAV_v<version>_Documentation.zip` | Source and documents for that release. |
| `SHA256SUMS.txt` | The SHA-256 of each file above. |

Check a download before you run it, and compare the result with the line for
that file in `SHA256SUMS.txt`:

```powershell
Get-FileHash .\SAV_v1.0.4_Setup.exe -Algorithm SHA256
```

Each release also carries `sav-release.json` and its signature,
`sav-release.json.sig`. SAV checks these itself before offering an update.
The release key's ID is `08ea01b6ca098fca6ed502b754d901ba`; the backup key's is
`32c4c41d592db29d2e4eba8610a86bbf`. The full public keys are in
[ShippedTrust.cs](src/SAV.Updates/ShippedTrust.cs), and
[RELEASE_SIGNING.md](docs/RELEASE_SIGNING.md) explains how to check a
signature yourself.

## Running it

**Installed:** start *Steam Account Vault* from the desktop icon, if you kept
that option in the installer, or from the Start menu. Uninstall it from Windows
Settings > Apps. The uninstaller asks whether to keep or delete your data in
`%LOCALAPPDATA%\SteamAccountVault`; it keeps it unless you choose otherwise.
Steam is not touched either way.

**Portable:** unzip anywhere and run `SteamAccountVault.exe`. Nothing is
installed. SAV keeps its own data in `%LOCALAPPDATA%\SteamAccountVault`, the
same folder the installed version uses.

**Demo mode:** `SteamAccountVault.exe --mock` runs against twelve invented
accounts and never touches Steam. Useful for a look round before trusting it.

Other switches: `--ar` starts in Arabic, `--screenshot <path>` renders the
window to a PNG and exits.

## Using it

1. **Add an account** — click *Add Account*. SAV opens Steam; you sign in there
   and complete Steam Guard. Come back and press *Refresh*.
2. **Switch** — click *Switch* on any card. Watch the four steps; the result
   tells you whether it was verified.
3. **Tray** — SAV lives in the notification area. Right-click for the current
   account, favourites and quick switch. Closing the window hides it there.

SAV refuses to switch while a game is running, and never force-closes anything.

## Updates

Settings > Updates checks this repository's releases when you press *Check for
updates*, or once a day if you turn that on (it is off by default). A check
sends no account details. SAV uses a release only if its description is signed
with the key built into SAV and the download matches the signed size and
SHA-256; anything else is refused and nothing from it is used. Nothing is
downloaded or installed until you confirm. If an installation fails, the
installer puts the previous version back, and SAV never reports an update as
successful unless the new version is running and the installer recorded that
it finished. Details: [the update design](docs/UPDATE_SECURITY_DESIGN.md).

## Languages

English and Arabic, switchable live from the header. Arabic flips the whole
interface to a right-to-left layout.

## Where your data lives

| What | Where |
|---|---|
| Your labels, groups, favourites, history | `%LOCALAPPDATA%\SteamAccountVault\accounts.db` |
| A backup of that database, refreshed at each start | `%LOCALAPPDATA%\SteamAccountVault\accounts.db.bak` |
| The backup before that one | `%LOCALAPPDATA%\SteamAccountVault\accounts.db.bak.1` |
| Your Steam credentials | **With Steam. Never with SAV.** |

The names, groups and notes you type are encrypted with Windows DPAPI for your
Windows account. Steam's own account names and IDs are stored as Steam itself
stores them in `loginusers.vdf`: unencrypted.

SAV cannot delete a Steam account. An account you do not want to see can be
**archived**, which only hides it in SAV. The only records SAV can delete are
*Unlinked* ones, which belong to no Steam account.

## Troubleshooting

- **Windows SmartScreen warns about the download.** Expected: the files carry no
  Windows Authenticode signature (see
  [the difference](#signed-updates-unsigned-windows-files)). Check the SHA-256
  first.
- **"Smart App Control blocked an app that may be unsafe."** Some Windows 11 PCs
  have Smart App Control on. It blocks unsigned programs it does not know, with
  no "run anyway", so SAV cannot be installed or run there.
- **"Steam is asking for authentication."** Steam no longer has a usable
  remembered session for that account. Sign in to it yourself in the official
  Steam client, with *Remember my password* ticked. SAV never asks for, sees or
  stores your password or Steam Guard codes.
- **A switch ends UNVERIFIED.** Steam selected the account, but SAV found no
  session it could confirm. For an account set to start offline this can be
  expected; see [Known limitations](docs/KNOWN_LIMITATIONS.md).
- **"Steam did not come back up."** Open Steam yourself and choose the account.
  SAV only changes which remembered account Steam starts with.
- **SAV will not switch.** A game is running. Close it first; SAV never
  force-closes anything.
- **An account shows *Previously Remembered*.** Steam no longer lists it as
  remembered. Sign in to it once in Steam and press *Refresh*.
- **A record shows *Unlinked*.** It is a record in SAV that is not tied to any
  Steam account. Use *Link…* or *Delete…* on it; linking it to an account
  that already has a record offers to merge the two.
- **Rows show *Locked*.** Those details were encrypted for another Windows
  account, or cannot be decrypted here. See
  [Known limitations](docs/KNOWN_LIMITATIONS.md).
- **Anything else.** The Diagnostics page can export a sanitised report (no
  authentication data, account IDs cut to their last four digits). Read it
  before you attach it to a bug report.

## Build from source

The .NET 10 SDK is required, 10.0.405 or later. If it was installed user-local, `dotnet` is not on
`PATH`:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1 build
powershell -ExecutionPolicy Bypass -File tools\build.ps1 test
```

Integration tests that touch the real Steam client are **skipped** unless you
set `SAV_RUN_REAL_STEAM_TESTS=1`. They are read-only.

## Signed updates, unsigned Windows files

These are two different signatures. SAV has the first and not the second.

| | Project update signature | Windows Authenticode |
|---|---|---|
| Does SAV have it? | **Yes** | **No** |
| What it is | `sav-release.json.sig`, made with this project's own release key | A certificate built into an `.exe` that names its publisher to Windows |
| Who checks it | SAV, before it offers an update | Windows, including SmartScreen |
| What it covers | The release description, which lists the exact name, size and SHA-256 of the setup and the portable zip | The `.exe` file itself |

So Windows shows no verified publisher, and SmartScreen may warn you. The update
signature does not change that.

SAV cannot check the first copy you download by hand. Compare its SHA-256 with
`SHA256SUMS.txt`. That file is not signed itself; for a stronger check, verify
the release signature as [RELEASE_SIGNING.md](docs/RELEASE_SIGNING.md) describes.

## Documentation

- [Known limitations](docs/KNOWN_LIMITATIONS.md) — read this one
- [User guide](docs/USER_GUIDE_EN.md) — installing, switching and updating, step by step
- [Release notes 1.0.4](docs/RELEASE_NOTES_1.0.4.md) and [test report 1.0.4](docs/TEST_REPORT_1.0.4.md)
- For 1.0.3: [release notes](docs/RELEASE_NOTES_1.0.3.md), [test report](docs/TEST_REPORT_1.0.3.md), [security audit of the updater](docs/AUDIT_REPORT_1.0.3.md), [privacy report](docs/PRIVACY_REPORT_1.0.3.md)
- [Screenshots](docs/screenshots/README.md) — rendered from demo data
- [Root cause analysis](docs/ROOT_CAUSE_ANALYSIS.md) — why the earlier attempts didn't work
- [Steam compatibility research](docs/STEAM_COMPATIBILITY_RESEARCH.md)
- [Feasibility report](docs/FEASIBILITY_REPORT.md) — simulated results
- [Real test results](docs/REAL_TEST_RESULTS.md) — real-Steam results, kept separate
- [Security](docs/SECURITY.md) · [Threat model](docs/THREAT_MODEL.md) · [Privacy](docs/PRIVACY_POLICY.md)

## Licence

MIT. No code was copied from TcNo Account Switcher (GPLv3) or any other project.
