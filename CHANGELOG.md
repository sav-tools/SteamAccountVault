# Changelog

## 1.0.4 -- 2026-12-25

A security maintenance release that also improves installing and removing SAV.
It replaces two outdated components inside the package. No setting or database
format changes, and how SAV switches accounts is untouched. 1.0.3 was signed but
never published.

### Security
- **.NET runtime 10.0.15 to 10.0.16.** The runtime ships inside SAV, so
  Windows Update does not fix it. 10.0.16 closes six advisories that name the
  runtime SAV ships. Most closely related to what SAV does: two
  denial-of-service bugs in reading JSON, which SAV does with GitHub's answer
  to an update check (size-limited, over HTTPS, from approved hosts only).
- **SQLite 3.53.4 to 3.55.0.** 3.54.0 fixed ten published CVEs. They need a
  crafted database file or hostile SQL, and SAV opens only its own database
  and backups.
- No attack on SAV through any of these is known. An outside review found the
  outdated versions before 1.0.3 was published.

### Added -- installer
- **Desktop shortcut,** offered in the installer and ticked by default. An
  upgrade remembers your answer and does not bring back an icon you deleted. An
  update from inside SAV never adds or removes one.
- **Keep or delete your SAV data when uninstalling.** Keep is the default, and a
  silent uninstall always keeps. Delete asks for confirmation, is refused while
  a portable copy is running, removes only files SAV creates, and never touches
  Steam. If one of those files cannot be deleted, the closing message says so.

### Fixed
- **A damaged Steam file could freeze SAV.** Very long runs of blank lines in
  `config.vdf` held the window. Found by a new hostile-input test.
- **An unusable account list says so.** One kind of damaged `loginusers.vdf`
  gave an empty list with no reason, and Steam's number for "no account" was
  listed as an account.
- **Saving settings never writes through a link** left under its temporary
  file name, and never opens a file that took that name in between.
- **The warning over the account list names the right cause.** A damaged record
  in SAV's own database was reported as Steam's list being unreadable.
- **A long group name no longer cuts off a card's button.** The card grows to
  fit. In the Arabic list and table, long English group names are shortened at
  the right end.
- **An upgrade removes program files the new version no longer has.** One
  runtime file carries its build number in its name. Without this, the old one
  would have stayed in the program folder, also after uninstalling.
- **A failed or cancelled upgrade by hand puts the old version back.** Only an
  update started from inside SAV had a way back; running the setup yourself could
  leave a mix of two versions. The program files, the uninstaller and the Windows
  registration are now all restored, and the setup says if anything could not be.
  A first install that fails removes what it wrote.
- **Setup and uninstall do not follow links in the program folder.** If the
  folder, or anything of SAV's in it, is a link or cannot be examined, they stop
  before changing anything. A failed setup looks again before it puts the old
  version back, and before every further try. If it finds a link then, it touches
  no more files, says that the old version is not completely back, and does not
  start SAV.
- **"Put back" is decided by a file's content.** When a file is held open and
  cannot be copied back, the setup compares it with its copy byte by byte. If they
  differ, or the file cannot be read, it counts as not put back. An old file whose
  copy has disappeared from the temporary folder is left alone and counted the same way.
- **An update that cannot put the old version back does not start SAV.** Before, it
  started whatever was in the folder. Now a message says what happened and which
  setup file to run to repair it. When everything is back, SAV starts as before.
- **A failed update puts back every old file.** When an update failed while
  writing one of the language folders, the other files in that folder stayed on
  the new version. SAV recorded that the restore had failed, but the folder was
  a mix of two versions. 1.0.3's installer has this fault.

### Changed -- for maintainers
- `tools/Test-ShippedDependencies.ps1` inspects the finished build: the runtime
  version, the SQLite engine (by asking the DLL itself), and every shipped
  package and runtime pack against GitHub's advisory database.
  `tools/package.ps1` stops if it fails. The usual NuGet check saw neither of
  the two problems above.
- `global.json` refuses an SDK older than 10.0.405, which carries 10.0.16.
- `tools/installer-test` drives the real installer and uninstaller pages inside
  Windows Sandbox. Deleting data is tested only there.
- Two real Windows users and hostile input were tested in Windows Sandbox
  against the shipped files, and SAV's database code was killed 20 times while
  it removed old plain text; see `docs/TEST_REPORT_1.0.4.md`.
- The upgrade test starts from the released 1.0.3 files and also covers failed
  updates and failed upgrades by hand, stopped early and late.
- The list of data files the uninstaller deletes is compared with the files that
  SAV's own store and recovery code really leave (`UninstallDataListTests`).

## 1.0.3 -- 2026-12-21

In-app updates, built so that nothing is downloaded or installed without the
user's say-so and nothing is installed that a pinned key has not signed; and
the fixes from an independent pre-release review. Steam, its sessions,
online/offline preferences, the encryption itself and the recovery code are not
touched. The database format is unchanged.

### Fixed -- from two independent reviews (`docs/AUDIT_REPORT_1.0.3.md`, parts 2 and 3)
- **Old plain text is really gone before SAV says so.** After encrypting an
  older database, freed copies of names and notes stayed in the file until SAV
  closed, and a crash at the wrong moment left them there for good. The first
  start of 1.0.3 clears existing databases once.
- **A switch is verified by consecutive readings of one Steam process.** A gap
  or a restart in between now starts the count again.
- **An offline switch needs a new login record,** not merely a recent one.
- **Cancelling before Steam starts puts the previous account selection back,**
  and SAV says what a cancelled switch left behind.
- **The updater never touches files through a redirected folder,** including
  the clean-up at every start.
- **"Newest release seen" can no longer be forgotten silently,** also when
  Windows refuses to say whether the record exists.
- **A switch that fails while the account selection is being written** says
  whether the selection is unchanged, was put back, or could not be put back.

### Added -- updates
- Settings has an **Updates** card: installed version, last check, status,
  release notes, download size and progress, and the buttons Check for
  updates, Download and install, Install now, Close SAV and install, Later,
  Cancel, Retry and Open the release page. The sidebar shows a small "Update
  available" marker that opens Settings; it is separate from Refresh.
- **Daily check**, off by default. It only ever shows a result.
- Every release carries a manifest signed with ECDSA P-256 / SHA-256 over a
  domain label and the raw bytes, verified against keys built into SAV before
  anything in it is read. Product, channel, architecture, version, release id,
  exact file name, length and SHA-256 are all checked. Drafts, pre-releases,
  downgrades, stale or mismatched manifests, unsafe file names and redirects
  to unapproved hosts are refused. See `docs/UPDATE_SECURITY_DESIGN.md`.
- Downloads are written to a user-and-SYSTEM-only folder, verified, and
  verified again through a held handle just before the installer starts.
- The installer has an update mode: waits for SAV to close, keeps the
  previous program files and restores them if the install fails, and starts
  SAV again. Files only the new version has are removed on rollback, and the
  installer records how far it got. The next start reports updated only when
  the new version is running and that record says the install finished;
  otherwise not applied, or unknown (for example after a power cut).
- Portable copies download the verified zip and are never installed over.
- `tools/SAV.ReleaseSigner` and `docs/RELEASE_SIGNING.md`: key generation
  (passphrase-encrypted, refused inside a git tree), manifest, sign, verify,
  rotation.
- `tools/E2E-Update.ps1`: an isolated end-to-end update test with its own app
  identity, a throwaway key, a tampered package, a failed install with
  rollback and a clean update.

### Update source
- Releases come from `github.com/sav-tools/SteamAccountVault`, signed
  with release key `08ea01b6ca098fca6ed502b754d901ba`. A second, offline
  backup key (`32c4c41d592db29d2e4eba8610a86bbf`) is also trusted, for
  replacing the first if it is ever lost or leaked. SAV contacts GitHub only
  when you press Check for updates, or once a day if you turn that on.

### Changed
- The Settings language hint is translated (it was the last English text
  typed into the markup).
- `PRIVACY_POLICY.md` and `SECURITY.md` describe the update check: what it
  sends (nothing about you) and when (only when asked).

### Publication and packaging
- `tools/Export-Public.ps1` builds the publication copy from a committed tree
  with an allowlist (an unclassified file stops it), fresh history and no
  commit. The release's source and documentation zips are now built from that
  copy, so maintainer notes, live-test tools and reference images no longer
  ship in them.
- `tools/Test-PublicPrivacy.ps1`: a privacy gate over folders, git history,
  nested archives and binaries that reports labels, never values.
- `THIRD_PARTY_NOTICES.md` ships with the program, as the bundled libraries'
  licences require. Also new: `SECURITY.md`, `CONTRIBUTING.md`, issue and pull
  request templates, a read-only CI workflow with pinned actions and no
  publishing, release notes in English and Arabic, and screenshots of every
  update state rendered from demo data.
- The READMEs gain download, installation, update and troubleshooting
  sections.
- **Corrected after the release files were built**, so the copies inside the
  1.0.3 archives still have the old text: both READMEs, both user guides,
  `KNOWN_LIMITATIONS.md`, and the security, privacy and test documents. The
  program is unchanged.

### Tests
- 704 unit + 142 desktop tests (from 512 + 70), also passing in the clean
  public copy on its own. Twelve revert-checks over the updater's guards and 45
  over the two reviews' fixes all go red. The isolated E2E passed 30/30 checks, including a failed install
  whose restore was blocked (reported as Unknown, never success). A normal
  upgrade from 1.0.2 and an uninstall passed 27/27 (`tools/upgrade-test/`). Reports:
  `docs/TEST_REPORT_1.0.3.md`, `docs/AUDIT_REPORT_1.0.3.md`,
  `docs/PRIVACY_REPORT_1.0.3.md`.

## 1.0.2 -- 2026-12-18

Account cards that are easier to read, and one privacy fix in how SAV clears
old text out of its database. Steam, its sessions, its token cache and its
online/offline preferences are not touched by anything in this release. The
database format is unchanged, so 1.0.0, 1.0.1 and 1.0.2 read each other's
files.

### Changed -- account cards
- The account name is larger (17 DIP, SemiBold) and wraps onto a second line
  instead of being cut off: "Mount and Blade II: Bannerlord" used to read
  "Mount and Bla...". Only a name too long for two lines ends in "...".
- The Steam account name under it is slightly larger (12.5 DIP).
- The status badge, the Locked marker and the group chip have their own row,
  so they no longer take width from the name.
- Cards are larger (360 x 184 DIP, from 330 x 146). This also fixes the group
  chip, which the old height squeezed into an empty bar.
- Hovering a name shows the full name and the Steam account name, in the card,
  the compact list and the table.
- Names take their reading direction from their own letters. In the Arabic
  interface an English name reads left to right and still lines up beside the
  avatar (it used to be cut from the wrong end, with a trailing colon moved to
  the front); in the English interface an Arabic name does the reverse.

### Fixed -- privacy
- When SAV re-encrypts a record that an old build wrote in plain text, it then
  empties the database's write-ahead log, where the old text can still sit.
  If another program had the database open at that moment, SQLite skipped
  that step and said so in a result SAV did not read. SAV then reported
  **High protection** while the old text could still be in
  `accounts.db-wal`. It now checks that result. If the log could not be
  emptied, the footer says old copies may remain and SAV retries on the next
  start.
- The test that checks this failed now and then (3 of 15 full runs). The
  cause was the test's own setup, not SAV: the connection meant to keep the
  log on disk never read from it, so SQLite did not count it, and another test
  clearing connection pools at the same moment emptied the log early. The test
  setup is fixed and the check is unchanged.

## 1.0.1 -- 2026-12-18

A focused fix to how SAV labels records that name no Steam account. Steam,
its sessions, its token cache and its online/offline preferences are not
touched by anything in this release, and the database format is unchanged, so
1.0.0 and 1.0.1 read each other's files.

### Why
A user saw two accounts labelled **Previously Remembered** after adding more
accounts, and reasonably concluded Steam had evicted their sessions. Steam had
lost nothing: every account it remembered was still there, each with its
session key. The two rows were labels carried over from the 0.3–0.5 previews'
`catalog.json`, which never stored an account name or SteamID. They had been
Previously Remembered from the day they were imported, because 1.0.0 used that
status for every record Steam did not list -- including records that never
named an account.

### Changed
- New status **Unlinked** for a record that names no Steam account.
  **Previously Remembered** now means only what it says: SAV knows the account
  and Steam no longer lists it.
- The first tile is now **Steam Accounts** (accounts Steam lists) instead of a
  total of every row, and a new **Unlinked Records** tile sits beside
  **Previously Remembered**. The footer gives all three. Previously nine Steam
  accounts plus three labels read as "Total 12".
- The status filter offers **Unlinked**.
- The Add Account window's "Accounts Steam currently remembers" line lists
  only accounts Steam lists, so its names match its number.
- The 13 screenshots in `docs/design` are re-rendered from demo data for this
  build. The demo data gains one unlinked record, and two review switches
  (`--mock --unlinked`, `--mock --link`) render the new card and dialog;
  the link render closes the dialog without confirming.

### Added
- **Link…** on an unlinked record: choose the Steam account it belongs to.
  Accounts with similar names are marked *Possible match*; nothing is ever
  linked or merged without your choice and confirmation.
- When that account already has a record, the two are **merged** into it.
  Anything only one record has is kept; every detail they disagree on -- name,
  group, notes, colour, favourite, archived -- is a question you answer, with
  no default (notes can keep both). Switch history moves with the record.
- **Delete…** on an unlinked record, after a confirmation that defaults to No.
- Link, merge and delete each re-check the database inside their own
  transaction, so a dialog left open while something else changed is refused
  rather than acting on stale data; a failure part way through leaves both
  records exactly as they were. Records whose details cannot be decrypted on
  this Windows account cannot be linked, merged or deleted.

### Fixed (documentation)
- `KNOWN_LIMITATIONS.md` said the `catalog.json` records were never imported
  into the database. On the development machine they were, once, by hand. It
  now says so, explains Previously Remembered versus Unlinked, and records
  what is known about Steam's limit on remembered accounts (no documented
  figure; nine observed with none dropped).

## 1.0.0 -- 2026-12-18

First release. Not code-signed: verify `SHA256SUMS.txt` before running.

### What it does
- Switches between Steam accounts using Steam's own remembered sessions, and
  reports a switch as successful only once the account is confirmed signed in.
- **Offline accounts are supported as they are.** A switch to an account that
  starts offline is verified from Steam's own login record, without taking it
  online; when that is not possible the switch is reported as Unverified.
- Account management: your own names, groups, notes, colours, favourites,
  archiving, search and filters, and a switching history.
- Accounts Steam has forgotten stay listed as **Previously Remembered**, with
  your details kept; SAV refuses to switch to them and points you to Steam.
- An account newly signed in through Steam appears in a running SAV on its
  next five-second check, without pressing Refresh.
- Your names, groups and notes are encrypted with Windows DPAPI for your
  Windows account. Steam's own account names and IDs are not.
- English and Arabic (right-to-left), light and dark themes, card, list and
  table views, optional Windows Hello lock, one window per Windows user.
- Per-user installer with no administrator prompt. Upgrading keeps your data
  and settings; uninstalling keeps your data, keeps any file in the install
  folder that SAV did not put there, and never touches Steam.

### Verified on a real machine
Online and offline switches; a Windows restart and a full power-off; three
accounts added through the official client while SAV ran; install, upgrade
and uninstall. One machine and one person's accounts -- see
`docs/REAL_TEST_RESULTS.md` for what was measured and
`docs/KNOWN_LIMITATIONS.md` for what was not.

## 2026-12-06 — Phase 0: investigation and proven switching

### Added
- Working Steam adapter and switching engine (`prototype/SteamAccountVault.psm1`):
  install/process/active-account detection, account discovery from non-secret
  metadata, preflight, graceful shutdown, switch, and verified identity check.
- `prototype/Run-Tests.ps1` — 46 tests (synthetic fixtures + injected probes).
- `prototype/Run-LiveCycle.ps1` — real-switch harness, gated by `-IAmAuthorised`.
- `prototype/Check-NoIdentifiers.ps1` — pre-commit identifier-leak guard.
- Documentation: root cause analysis, Steam compatibility research, feasibility
  report, real test results, live test plan, decisions, tasks, progress.
- .NET SDK 10.0.404 installed user-local; verified by compiling.

### Verified against real Steam
- **Account switching works, is verified, and is repeatable.** 19 real switches;
  online accounts 6/6 verified in a full cycle at 9.2–9.9 s each; graceful
  shutdown 3.9–4.7 s; zero Steam Guard prompts; zero credentials handled; no
  corruption; machine left on its original account.
- 8 of 9 required capabilities verified against real Steam.

### Fixed
- **Offline-mode accounts were reported as `AuthenticationRequired`.** Accounts
  flagged `WantsOfflineMode=1` never populate `ActiveUser`, so three of the six
  accounts on this machine produced a false failure. Added an offline-capable
  secondary signal and the honest `SwitchedNotSignedIn` outcome.
- **Verification could trust stale state.** `ActiveProcess` retains the previous
  pid/ActiveUser after shutdown, and reads 0 during normal startup. Added
  live-pid and new-pid checks, a dwell, and a stable-read requirement.
- **Mutation was computed from a stale read.** Steam rewrites `loginusers.vdf`
  around logon/shutdown, so the file is now re-read and re-gated after exit.
- **`AutoLoginUser` was not restored on failure.** Now saved and restored.
- **Masking leaked information.** `w****1` disclosed length and first/last
  character and collided between two real accounts. Now opaque hashes.
- Shutdown ignored `steamwebhelper.exe`; it now waits for helpers too.

### Changed
- **Registry-only switching is now the default.** Steam maintains the
  `loginusers.vdf` marker itself, so SAV does not write that file.

### Investigated
- The previous attempt never implemented Steam integration: zero hits for
  `Registry`, `loginusers`, `Process.Start`, `steam.exe`, `ActiveUser`,
  `AutoLoginUser`, `SteamID` and `Valve` across all 15 source files in both trees.
- **No six-account limit exists.** Only 4 accounts had ever logged on before the
  reported failure; the 6th succeeded two days later.
- The original symptom traces to TcNo Account Switcher (confirmed by the user)
  and its open issue #539 — an unverified launch after a hard kill.
