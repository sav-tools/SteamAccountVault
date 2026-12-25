# Contributing

Thank you for considering a contribution. SAV handles other people's Steam
accounts, so a few rules are firm.

## Rules that are not negotiable

A change will not be accepted if it makes SAV:

- ask for, store, or transmit a Steam password, Steam Guard code, token or cookie;
- read `ssfn*` files, the values in Steam's token caches, or Steam process memory;
- write `config.vdf`, inject code, hook input, or intercept network traffic;
- send any user data anywhere (the only network code is the update check);
- report a switch or an update as successful without verifying it.

`docs/SECURITY.md` and `docs/UPDATE_SECURITY_DESIGN.md` explain why.

## Never commit real account data

No real account names, persona names, SteamIDs or AccountIDs in code, tests,
docs, screenshots or commit messages. Use synthetic values; the test suites
already have examples. Screenshots must come from a `--mock` run.

Install the identifier guard as a pre-commit hook:

```powershell
Set-Content .git\hooks\pre-commit "#!/bin/sh`npowershell -NoProfile -ExecutionPolicy Bypass -File prototype/Check-NoIdentifiers.ps1"
```

## Building and testing

Requirements: Windows 11 (Windows 10 is not tested), the .NET 10 SDK, 10.0.405 or later (`global.json`).

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1 test
powershell -ExecutionPolicy Bypass -File prototype\Run-Tests.ps1
```

Restores run in locked mode: if you change a package, update the lock files
on purpose and run `dotnet list package --vulnerable --include-transitive`.
`TreatWarningsAsErrors` is on.

The tests never touch a real Steam installation. The integration tests that
read a live Steam client are skipped unless `SAV_RUN_REAL_STEAM_TESTS=1`, and
they are read-only; CI never sets it. Do not add any automated test that
signs in to Steam.

## Maintainer notes that are not published

Some code comments and documents cite `CLAUDE.md`, `DECISIONS.md` or other
maintainer working notes. Those files describe the maintainer's own test
machine and are not part of this repository. The rules in them that matter
to contributors are the ones above and in `docs/SECURITY.md`.

## Pull requests

- One topic per pull request, with a test that fails without the change.
- Interface text goes through `src/SAV.Localization/Strings.cs`, in English
  and Arabic; the markup tests reject hard-coded text.
- Describe what you verified, and what you could not.
