# Security audits of SAV 1.0.3

Two reviews are recorded here: a targeted one of the updater and installer
handoff, and after it an independent pre-release review of the whole source.
The second one is at the end, under "Independent pre-release review". It found
seven problems, some of them in code this first part calls sound and the rest
in code it did not cover.

# Part 1: updater and installer handoff

## Scope and method

An independent, read-only review of everything 1.0.3 adds: `src/SAV.Updates`,
the update card and its wiring in `SAV.Desktop`, the installer's `/UPDATE`
mode in `installer/SAV_Setup.nsi`, and the release signer
(`tools/SAV.ReleaseSigner`). The reviewer compared branch `v1.0.3` with the
1.0.2 tree, had no write access, and marked each finding CONFIRMED (shown in
code or by a probe) or PLAUSIBLE (reasoned, not reproduced).

**Result: no critical and no high findings.** One medium and six low findings
concerned the installer's failure handling, the signer's hygiene and places
where the design document promised more than the code did. Two were
informational. Findings 1 to 8 were fixed, and finding 9 is documented as
outside the threat model. Every fix is covered by a test or by the end-to-end
run, and two of them (RU11, RU12) by revert-checks.

## Findings and what was done

| # | Severity | Finding | Status |
|---|---|---|---|
| 1 | Medium, confirmed | "Updated to version X" could be shown over a half-written program folder. The verdict compared only the running version with the pending note. A power cut during the copy therefore read as Succeeded or NotApplied, never Unknown. A failed install's restore left files that only the new version has, and a failed restore was not detected. | **Fixed.** The installer writes its own record to `HKCU\Software\SteamAccountVault\UpdateResult`: `started:<v>` before the first file, `installed:<v>` at the end, and `restored` or `restore-failed` after a rollback. *Succeeded* now needs `installed:<target>` AND the target running; anything else is *NotApplied* or *Unknown*. The restore retries five times, and files new in this version are removed on rollback. Tested by a 12-case theory, by RU11 and by end-to-end scenarios B and B2. |
| 2 | Low, confirmed | An abort before any file was written still ran the rollback and overwrote the exit code. | **Fixed.** The rollback runs only once files have been touched (`FilesTouched`). |
| 3 | Low, plausible | If SAV took longer than the wait to exit, the update silently did nothing and SAV was not restarted. | **Fixed.** The wait is 180 s, then exit code 6 and SAV is restarted. Note: SAV's own storage work at close is documented in the design. |
| 4 | Low, plausible | The restarted SAV could inherit the staging folder as its working directory. | **Fixed.** `SetOutPath $INSTDIR` runs before every restart. |
| 5 | Low, plausible | Staged packages were often left behind (a running `Setup.exe` cannot be deleted; "Later" and portable downloads were never cleaned). | **Fixed.** Every start sweeps partial files and staged installers, and removes portable zips older than 14 days. Tested, with RU12. |
| 6 | Low, confirmed | The app and the installer read two different registry values for the install folder, so a disagreement could update another folder. | **Fixed.** In `/UPDATE` mode the installer requires `$INSTDIR` to equal the registered `InstallLocation` and carry SAV's ownership marker; otherwise it exits with code 3 and restarts SAV. |
| 7 | Low, confirmed | Signer hygiene: a passphrase environment variable was honoured for real keys, unencrypted and test keys could sign without warning, a test key printed the pin snippet, and the key file inherited its folder's ACL. | **Fixed.** The passphrase is read from the console only. A plain key without the test marker is refused, and a test key needs `--allow-test-key`. No pin snippet is printed for test keys. The key file gets a protected, user-only ACL, and key generation refuses to write inside a git tree. Smoke-tested. |
| 8 | Info | More than 20 newer drafts or pre-releases could hide the newest stable release. | **Fixed.** The list request asks for 100 per page. |
| 9 | Info | A same-user process that mapped the staged file writable *before* the lease was taken could change it after the second hash check. | **Documented, not changed.** It needs the same Windows user, who can already write to the install folder. It is outside the threat model; see `UPDATE_SECURITY_DESIGN.md`. |

## Areas the reviewer checked and found sound

- **Verify before parse:** the signature is checked over the domain label plus
  the exact manifest bytes, before parsing, with both files size-capped first.
- **Keys:** key ids are re-derived from the pinned key, which must be P-256.
  Unknown keys and mislabelled pins are refused.
- **Manifest:** unknown or duplicate fields are refused. The version must be
  canonical and match the tag, and file names are fixed by version and
  re-checked wherever they are used. Downgrades and replays are refused.
- **Network:** HTTPS on port 443 only, to pinned GitHub hosts. Redirects are
  followed by hand and re-checked at every hop (at most five). Bodies are
  capped while being read, and requests time out. URLs are built from pinned
  values, never from a response. There are no cookies and no tokens, and the
  User-Agent is fixed. Response content is never quoted in messages or logs.
- **Staging:** a user-and-SYSTEM-only folder, refused if it is a junction.
  (True of downloading only, as the later review showed: finding F5.)
  The download goes to a `.partial` file, hashed while it is written, and only
  a verified file is moved to its final name.
- **Handoff:** the installer is held open with `FileShare.Read` (no write,
  rename or delete) and re-hashed through that handle. It is started with
  constant `/S /UPDATE` arguments, never `/D`. Switching is suspended before
  the installer starts, and the data folder is never touched.
- **Demo and test code:** the demo engine can never start an installer.
  Test-identity code is compiled out of release builds, and the packager
  refuses a test build.
- **Shipped trust was empty during the review:** a release build stopped at
  "not configured" until a key and a repository were approved. Both were
  pinned afterwards (`sav-tools/SteamAccountVault`, two P-256 keys the owner
  generated), with a test pinning the exact values.

Not checked by the reviewer: whether the curve check's OID lookup can fail at
run time. If it did, verification would fail closed, not open.

## Outside this audit

The switching engine, authentication handling, database, DPAPI and recovery
code were not part of this first review. The second one covered them. The
executables are not Authenticode-signed; the update signature covers the
release description and, through its hashes, the packages, not the files
Windows SmartScreen looks at.

# Part 2: independent pre-release review

## Scope and method

An independent reviewer, working from the published source archive on another
system without a .NET SDK, read the code and ran one synthetic SQLite
experiment. The archive was an earlier candidate. The eight files the findings
name were compared with the build that was then about to be published (commit
`faf04d1`) and are identical in it, so **all seven findings applied to it.**
That build was never published.

Each finding was first reproduced by a test that failed on the unfixed code:
29 failing tests in the C# suite and 2 in the PowerShell reference suite. Then
the cause was fixed, and each fix was taken out again, one at a time, to see
its test fail. Line numbers below are those of `faf04d1`.

| # | Finding | Where | Reproduced as | Fix |
|---|---|---|---|---|
| F1 | After encrypting an old database, SAV said the old plain text was gone while it was still in the main file. In WAL mode a `VACUUM` writes the rebuilt file to the log; without a further checkpoint the freed pages stay readable for as long as SAV is open. | `AccountStore.cs:869` | 61 plain-text markers in the database files while SAV was open, under a state of *Protected* | A second, checked checkpoint after the `VACUUM`. If it is blocked, the state says old text may remain and the work stays owed. |
| F2 | The note "a scrub is still owed" was written only when a scrub failed. A process killed between encrypting and scrubbing left nothing for the next start to act on. | `AccountStore.cs:814`, `:701`, `:573` | the database copied at that instant, then opened: *Protected*, with the text still in it | The note is written in the same transaction as the encrypted rows, for migration, repair and "start again". It is removed only after the whole scrub succeeded. If it cannot be read, the answer is "owed". |
| F3 | "Three consecutive readings" were neither consecutive nor from one Steam process: an untrusted reading was skipped rather than ending the run, and the process id was not part of it. The "nobody signed in" wait had the same gap. | `ActiveAccountVerifier.cs:121` | a switch reported *Completed* across a gap, and across three different process ids | A reading that is not trusted, or comes from another process, starts the run and the wait again. The same was fixed in the PowerShell reference module. |
| F4 | Five seconds of slack let the login record of the session just *ended* count as proof of the new offline session after a quick restart. | `OfflineSessionEvidence.cs:44` | an offline switch reported verified from a record 3 s older than the client | The only allowance left is the one there is a reason for: Steam's stamp is a whole second. A switch also reads the target's record after Steam has closed and requires a newer one afterwards, and the evidence is tied to the process being verified. If the earlier record cannot be read, the switch is reported as unverified. |
| F5 | Downloading refused a staging folder that is a junction. The sweep at every start did not, and deleted matching files through it. | `UpdateStartup.cs:16`, `UpdateStaging.cs:162` | harmless stand-in files in another folder deleted through a real junction | One shared check, used by every read, write and delete in that folder and by the folder above it. |
| F6 | Cancelling between writing the account selection and starting Steam left Steam pointing at an account it never opened. | `SwitchCoordinator.cs:258` | selection left on the target, nothing restored | The previous selection is put back, and the message says whether that worked. After Steam has started nothing is written underneath it, and the switch is reported as unverified. |
| F7 | "The newest release ever accepted" was remembered on a best-effort basis: a failed write or an unreadable file silently reset it. | `UpdateService.cs:177`, `UpdatePolicy.cs:80` | a release offered though its acceptance could not be stored; an unreadable record treated as a first run | A release is offered only once its version is on disk. A record that cannot be read is neither guessed at nor overwritten. A damaged one is started again, and the update card says so. |

Found while fixing these, and fixed with them:

- Databases already encrypted by 1.0.2 or earlier can be in the state F1 and F2
  describe, and nothing in the file says so. A file that has never recorded a
  complete scrub now gets one, once, at the first start.
- A record that could not be encrypted automatically, and was later renamed,
  linked, merged or deleted by hand, left its plain text in the log.
- A failed switch could rewrite the selection underneath a Steam that was
  already running, and a restore that found no registry key was counted as done.

## What this does not claim

- The interrupted-migration tests copy the database at the exact instant a kill
  would leave it. They do not kill a real process or cut the power.
- Nothing here promises that old text cannot be recovered from the drive itself:
  space the file gave back, SSD wear levelling, volume snapshots and earlier
  backups are out of reach. See `KNOWN_LIMITATIONS.md`.
- The switching changes were tested against a simulated Steam only. No real
  switch has been made with them.
- The check for a redirected folder is made at the moment of use and is not a
  lock. It does not stop a program already running as the same user from
  swapping the folder in between.
- The fixes above were read by the same reviewer afterwards; see part 3. The
  fixes in part 3 have been checked by the developer only.

# Part 3: independent follow-up review

The reviewer then read the source archive of the next build (commit `39fbb83`),
found all seven fixes substantive, and repeated the F1/F2 database experiment
with the new sequence: nothing left after the second checkpoint. The review was
of source code only; it did not run SAV or its tests, and it is not a security
certification. It asked for two narrower points to be checked on Windows. Both
were real, and that build was not published either.

| # | Point | Where (`39fbb83`) | Reproduced as | Fix |
|---|---|---|---|---|
| H1 | A switch changes two registry values. If the first was written, the second failed, and putting the first back failed too, SAV said the selection "had not been changed". | `WindowsSteamAdapter.cs:550`, `SwitchCoordinator.cs:252` | the target's name left behind under a report of *unchanged* | The adapter reports what became of its own unfinished write: unchanged, put back, or not put back. It decides by reading the values again, and "cannot be read" counts as not put back. The screen says which of the three it was. |
| H2 | .NET's `Exists` answers "no" both when a file is missing and when Windows refuses to say. A hidden history file was taken for a first run, and a hidden folder for one that is not a junction. | `UpdatePolicy.cs:119`, `StagingFolder.cs:37` | real NTFS permissions on temporary files: *FirstRun*, and *not redirected* | Attributes are read directly. Only "not found" means absent; any other answer means unavailable, or not SAV's folder. |

Fixed with them:

- A history record with a missing field, such as `{}`, was accepted as "no
  release seen yet". Every field is now required, and such a record is reported
  as damaged. A recorded "none seen yet" is still valid.
- An update note that Windows refuses to describe was reported as "no update".
  It is now *Unknown*.
- If the staging folder could not be listed, the clean-up at start threw, and
  the verdict on the last update was lost with it. The clean-up now waits.
- The PowerShell reference module always said "original state restored" after a
  failed write, and never put the second value back.
- The updater's small files are flushed to the drive before they take their
  real name.

Eleven new test cases failed before the fixes. Each fix was then taken out in
turn, 14 more in all, and every one was caught. Doing so showed that an earlier
F7 test had stopped testing the failed write, because H2's fix now refuses
sooner; that test was repaired.

What this does not claim: the flush asks Windows to write the file through, and
a drive that ignores the request can still lose it. H1 is tested with faults
injected into values held in memory, never with Steam's own registry key. When
this was written, no real Steam switch had been made with the changed code;
three were made and verified afterwards, on 2026-12-21 (`REAL_TEST_RESULTS.md`).
None of them exercised a cancel or a failed write.
