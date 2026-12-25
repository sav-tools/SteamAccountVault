# Test report -- SAV 1.0.4

2026-12-25. One Windows 11 computer, and a clean Windows Sandbox on it for the
installer, the two-user test and hostile input. Simulated and real-Steam results are kept
apart. When this was written there was no real-Steam result for this version.

## What changed, and so what was tested

1.0.4 replaces the .NET runtime (10.0.15 to 10.0.16) and SQLite (3.53.4 to
3.55.0), and makes the installer delete program files that a new version no
longer has and put back every file after a failed update. The installer also
offers a desktop shortcut, and the uninstaller offers to delete SAV's own data.
No code that switches accounts, encrypts data, recovers a database or checks an
update was changed. All of it runs on the new components, so the
whole suite was run again.

The hostile-input test then found four small faults, which are fixed here. All
four need a damaged file or a planted link in the user's own folders:

1. A damaged `config.vdf` with very long runs of blank lines froze the window.
   Finding one name in it took longer than any sensible wait.
2. A `loginusers.vdf` whose `users` entry is a value and not a block gave an
   empty list with no reason.
3. The number Steam uses for "no account" was listed as an account.
4. Saving settings wrote through a link left under its temporary file name.

Each has a unit test that fails without its fix.

## Results

| Check | Result |
|---|---|
| Unit and desktop tests, simulated Steam only | 854 of 854 pass (712 + 142) |
| Tests that need the real Steam client | 8 skipped, not run |
| PowerShell reference suite, synthetic data | 50 of 50 pass |
| SQLite engine loaded by SAV | 3.55.0, asserted by a test (at least 3.54.0) |
| Lock files | SQLite is the only package that changed |
| Recovery grid: damaged, missing and locked database files | 1,152 of 1,152 rows clean |
| What the finished build ships (`tools/Test-ShippedDependencies.ps1`) | .NET 10.0.16, SQLite 3.55.0, 13 packages and runtime packs with 0 published advisories. The same check fails on 1.0.3, as it should |
| `dotnet list package --vulnerable` | Clean, as it also was for 1.0.3: it does not see the two problems fixed here |
| Installer over the released 1.0.3 files, separate test identity | 47 of 47 pass |
| In-app update from the released 1.0.3 code (.NET 10.0.15), separate test identity, throwaway key, releases read from a local folder instead of GitHub | 30 of 30 pass |
| Real 1.0.3 and 1.0.4 installers in Windows Sandbox, every page clicked with the mouse (`tools/installer-test`) | 56 of 56 pass, with Smart App Control turned off there |
| Hostile input against the shipped files, in Windows Sandbox | 84 of 84 pass |
| Two real Windows users in Windows Sandbox | 56 of 56 pass |
| The real SAV window over damaged Steam files and damaged SAV data, in Windows Sandbox | 37 of 37 pass |
| The same installers with Smart App Control on | **Blocked by Windows**, both of them |

The installer test covers a refusal while SAV runs, a normal upgrade, an update
that fails before and one that fails after the renamed .NET file is written
(both put the old files back and leave no new one), a clean update, and the
uninstall. The in-app test covers a tampered download, two kinds of failed
install, and a clean update. In both, the user's real SAV, its data and Steam's
login settings were compared before and after and had not changed.

One .NET file has its build number in its name, so it changes with every
runtime update. The upgrade test finds the old one left behind when the new
clean-up is taken out, and finds nothing when it is in.

The Sandbox test runs the released 1.0.3, a failed and a clean update to 1.0.4,
an upgrade by hand, new installs with and without the shortcut, starting SAV
from the last page and from the desktop, and the Installed apps entry. It
uninstalls keeping the data (the default) and deleting it. Deleting removed
every file SAV creates and nothing else: the user's own files in the same
folder stayed, nothing was deleted through a folder link, and it was refused
while a portable copy ran or another program held the database. A decoy Steam
folder and Steam's registry settings were the same before and after.

A clean Windows Sandbox has Smart App Control on. It was turned off inside the
Sandbox, which is erased when it closes, because nothing without an
Authenticode signature could be tested there otherwise.

The late failure found a fault that 1.0.3's installer also has: the rest of the
language folder being written stayed on the new version, 11 files, even when the
lock was gone before the last retry. It is fixed, and the test was seen to fail
without the fix. Both update tests were run again after it.

### Hostile input, two Windows users, and the real window

The test program (`tools/security-test`) runs on the SAV libraries, .NET and SQLite taken from the
portable zip and records their SHA-256. All data in it is made up.

**Hostile input.** Steam account files that are oversized, 100,000 levels deep,
cut off, wrongly quoted, in the wrong encoding or full of control characters;
304,000 randomly damaged ones; damaged databases, backups, settings and update
files; and folder and file links pointing at somebody else's files. SAV did not
crash or hang, quoted none of the file's content in its messages, and changed
nothing behind the links that recovery, backup, settings and the updater
refuse. Two known behaviours were seen again: a single history row with an
impossible date hides the whole switch history, and the account store by itself
follows a folder link. SAV checks for that link when it starts, and asks.

**Two Windows users.** Both were standard users made inside the Sandbox. User A
saved four accounts. User B could not list, read or change A's SAV folder, and
could not touch A's downloaded update even inside a folder open to everyone.
Then B was handed full copies of A's database. B could not decrypt any of its
ten private values; SAV showed the accounts as *Locked* and refused every save;
nothing in the copy changed. Back as A, every record read exactly in A's own
database, in the copy B attacked, and in the copy SAV keeps when B chooses
"start again on this machine".

**The real window.** SAV opened and stayed responsive over seven damaged Steam
folders and changed no file in them. A crash note was forced: it held no name,
group, note, Windows user name or full SteamID, and neither did the diagnostic
report.

## Not tested when this was written

- **Real Steam switches with 1.0.4.** They were made with 1.0.3; see
  `REAL_TEST_RESULTS.md`.
- **A Windows administrator, or malware running as the same user.** SAV does not
  claim to stop either; see `THREAT_MODEL.md`.
- **Windows 10, or a second computer.** The Sandbox is a clean Windows, but of
  the same version, on the same computer, with an administrator account and no
  Steam.
- **An update downloaded from GitHub.** Not possible before publication.
