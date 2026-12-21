# Privacy report: SAV 1.0.3 publication copy and release candidate

> **Written before publication.** It describes the publication copy and the
> review candidate. The same gate was run again, and passed, on the final signed
> release files and on the repository with its history.

The development repository holds traces of the maintainer's machine and
accounts from earlier work. It stays private and is never pushed. What would
be published is:

1. a **fresh repository** made by `tools/Export-Public.ps1` from a committed
   tree, with new history;
2. the **release files** made by `tools/package.ps1`, whose source and
   documentation zips are built from that same export.

Both were scanned by `tools/Test-PublicPrivacy.ps1`. The gate prints what
*kind* of value it found and where, never the value itself, and its
self-test proves each rule fires.

## What goes in, and what is left out

The export works from an allowlist: every tracked file must be named as
included or excluded, and an unclassified file stops the export. 35 tracked
files are left out:

- the maintainer's working notes (`CLAUDE.md`, `PROJECT_STATUS.md`,
  `DECISIONS.md`, `TASKS.md`, `PROGRESS.json`, `BUG_TRACKER.md`,
  `TEST_RESULTS.md`, `ROADMAP.md`), which describe the test machine;
- `evidence/` and the live-test plans, which only make sense on that machine;
- the live-probe tools and the real-switch harness;
- the reference images supplied by the owner (publishing them needs their
  approval) and the stale 1.0.2 screenshots.

In the copy only, 122 last-four account handles in the documentation are
replaced by opaque labels (`acct-A` and so on), one label per handle, so the
documents still read consistently. Every relative link in the copy is checked
and resolves. The copy builds, and all 846 tests pass in it on their own.

## What the gate searches for

| Category | How |
|---|---|
| Windows user name, profile path, computer name | taken from the machine at run time; searched in every file as UTF-8, Latin-1 and UTF-16 (both byte alignments), so values inside DLLs and executables are found |
| The owner's personal name and e-mail | the git `user.name` / `user.email` of this repository and the global git config, plus any lines in an optional private terms file kept outside every repository |
| Real Steam IDs, account names, persona names | `prototype/Check-NoIdentifiers.ps1` over every folder, with the real values read from this machine's Steam config at run time |
| Last-four handles of real accounts | matched against this machine's real SteamIDs |
| Absolute paths into a user profile | any `C:\Users\<name>\` path except clear placeholders |
| Files that must never ship | databases and their `-wal`, `-shm` and journal files, backups, account catalogs, logs, Steam `.vdf` files, SAV preference and state files, key and certificate files, credentials files, crash dumps |
| Secrets by shape | PEM private keys, GitHub tokens, JSON web tokens (the form Steam session tokens take), Steam session cookies |
| Inside archives | zip files are expanded and searched recursively, to three levels |
| Git history | every commit, author, committer and message, once the fresh repository has its first commit |

Secret scanning is one row of this table, not the whole of it.

## Results

| Target | Result |
|---|---|
| Gate self-test | 11 of 11 planted values found; the control file is not flagged; no finding prints a searched value |
| Public copy (every file) | **pass**: no identifying value, no forbidden file, no secret |
| Release candidate: installer, portable zip, source zip, documentation zip | **pass** |

The release candidate produced two notes, which are not failures: two .NET
runtime files in the portable zip contain text that matches a search value.
Both are byte-identical to Microsoft's own packages and carry a valid
Microsoft signature, so SAV cannot have written into them. The gate treats a match inside a validly Microsoft-signed
binary as a note. Unsigned files, which include every SAV binary, are never
exempt.

## What a person has to check

- **Images.** Text drawn in an image cannot be searched. The 16 screenshots in
  `docs/screenshots/` were rendered by SAV 1.0.3 from its built-in demo data,
  after the demo database was reset, and each was looked at: demo accounts
  only, version 1.0.3 in the sidebar, a mock Steam path. The user's real
  database was compared before and after the renders and was unchanged. The
  only other image is the application icon.
- **The installer's payload** is compressed inside `Setup.exe`, so the gate
  sees it only through the portable zip, which holds the same files.
- **The owner's real name** is searched only through the git identity, unless
  they put it in the private terms file. Adding it is recommended before
  publication.

## Before anything is pushed

- Public commits are made as `sav-tools`, with a GitHub noreply address. The
  development repository's own author identity is never used there, and the
  gate fails if it appears.
- The gate is run again on the final repository after its first commit, so the
  history and the author are covered, and on the final release files. A failure
  stops the release.
- The identifier guard matches whole names. The publisher name, the author
  name and the address were therefore also compared with every Steam name on
  the machine for partial overlap.
