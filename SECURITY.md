# Reporting a security problem

Please **do not open a public issue** for a security problem.

Report it privately through this repository's **Security** tab, using
**"Report a vulnerability"** (GitHub private vulnerability reporting). Include
what you found, the version (Settings shows it), and the steps to reproduce.
Do not include your Steam account names, SteamIDs, or files from your Steam
folder: SAV never needs them to diagnose a problem, and a report should not
carry them either.

## What counts

Anything that could let SAV, or someone abusing it:

- expose, copy or send Steam credentials, tokens, session files or account data;
- install or run code that the release signing key did not sign (the updater);
- change files or settings outside what `docs/SECURITY.md` lists;
- report an account switch or an update as successful when it was not.

## Supported versions

Only the latest release receives fixes. The update check in Settings tells you
whether you have it.

## Design documents

- `docs/SECURITY.md` -- what SAV may and may not touch.
- `docs/THREAT_MODEL.md` -- threats considered.
- `docs/UPDATE_SECURITY_DESIGN.md` -- how updates are verified.
- `docs/RELEASE_SIGNING.md` -- release keys, verification and rotation.

The executables are **not Authenticode-signed**. Verify downloads against
`SHA256SUMS.txt`, or with `sav-release-signer verify` (see
`docs/RELEASE_SIGNING.md`).
