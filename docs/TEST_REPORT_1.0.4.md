# Test report -- SAV 1.0.4

2026-12-25 and 26. One Windows 11 computer, and a clean Windows Sandbox on it for the
installer, the two-user test and hostile input. Simulated and real-Steam results are kept
apart; the real ones are three switches and two restarts, below the simulated
table.

This file is inside the packages it describes, so its numbers were written before
the final packaging. The tests of the installer and the updates, and the unit,
desktop and PowerShell tests, were then run again on the final files with the same
result. The recovery grid, the database crash tests, hostile input, the 20 kills, the
two-user test and the real window were run on `1dd9b8f`; the program's source code has
not changed since. The logs are kept outside the packages.

The section "After publication" was added on 2026-12-26, after the release. The copy
inside the packages does not have it.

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

An independent review of the first 1.0.4 candidate (public commit `3bbe693`) then
found these, fixed here:

1. **Deleting data at uninstall missed two kinds of file** that SAV's recovery
   really leaves: `.db.owed` and backups set aside from `.bak.new`. It could also
   have taken a file of the user's named like one, such as
   `accounts.db.bak.kept-personal-backup.txt`. The list was
   written by hand, and so was the list in the test, with the same gap. Now a
   test runs SAV's own store and recovery code and compares what they leave with
   the uninstaller's list, and the Sandbox test does it with the shipped files.
   The closing message no longer calls the data deleted when a file of SAV's is
   still there.
2. **An upgrade by hand had no way back.** Only an update started by SAV had.
   Both now restore the old program files, the uninstaller, the ownership mark
   and the Windows registration.
3. **Links inside the program folder were followed.** Setup and uninstall now
   look at every path they are about to touch and stop, with nothing changed, at
   a link or at something they cannot examine.
4. **Saving settings** removed a leftover temporary file and then opened that
   name. It now creates the file or fails.
5. **One of the tests against the real Steam client** picked the wrong account
   while Steam was in an offline session. The same code now also runs on
   simulated Steam: closed, online, offline, in a game, and with no second
   account.

The same reviewer then looked at the second candidate (`1dd9b8f`), accepted these
fixes and found two gaps in how a failed setup puts the old version back. Both are
fixed here, in the installer only:

1. **It did not look for links again.** With pages, the old version is put back when
   the failed window is closed, which can be much later. A link made in between was
   followed. The setup now looks again before every try and before each file, and
   touches nothing more if it finds one. It says so and does not start SAV.
2. **It could call a file "put back" by its size and date alone**, when the file was
   held open and could not be copied. It now compares the bytes. A file it cannot
   read counts as not put back.

While fixing these, reading the code showed a third, in the same place. The setup keeps
its copy of the old version in the temporary folder. If something deleted that copy
after the failure, the setup took the old files for its own, **deleted them, and said
the old version was back**. It now remembers which files were there before. One whose
copy is gone is left alone and counts as not put back.

The reviewer accepted these. One precaution was then added: when the old version could
not be put back completely, an update no longer starts SAV. It shows a message with the
setup file that repairs it.

Two display faults are fixed as well. Both were in 1.0.3:

1. When a record in SAV's own database was damaged, the warning over the
   account list said that Steam's list could not be read. It now says whose
   data is damaged, and that some names, groups or accounts may be missing.
2. On an account card, a long group name could take a second line and cut off
   the button below it. The card now grows to fit. In the Arabic list and
   table, a long English group name was also shortened at the wrong end.

Tests lay out the real cards in English and Arabic, with long names, long
groups and the *Locked* badge, and check that no button is cut off. They fail
with the old layout. The screens were also looked at in both languages.

## Results

| Check | Result |
|---|---|
| Unit and desktop tests, simulated Steam only | 905 of 905 pass (754 + 151) |
| Tests that need the real Steam client | 8 skipped, not run |
| PowerShell reference suite, synthetic data | 50 of 50 pass |
| SQLite engine loaded by SAV | 3.55.0, asserted by a test (at least 3.54.0) |
| Lock files | SQLite is the only package that changed |
| Recovery grid: damaged, missing and locked database files | 1,152 of 1,152 rows clean |
| What the finished build ships (`tools/Test-ShippedDependencies.ps1`) | .NET 10.0.16, SQLite 3.55.0, 13 packages and runtime packs with 0 published advisories. The same check fails on 1.0.3, as it should |
| `dotnet list package --vulnerable` | Clean, as it also was for 1.0.3: it does not see the two problems fixed here |
| Installer over the released 1.0.3 files, separate test identity | 86 of 86 pass |
| In-app update from the released 1.0.3 code (.NET 10.0.15), separate test identity, throwaway key, releases read from a local folder instead of GitHub | 37 of 37 pass |
| Real 1.0.3 and 1.0.4 installers in Windows Sandbox, every page clicked with the mouse (`tools/installer-test`) | 143 of 143 pass, with Smart App Control turned off there |
| Hostile input against the shipped files, in Windows Sandbox | 84 of 84 pass |
| SAV's database code killed 20 times while removing old text (`tools/security-test`) | 20 of 20 recovered, 451 of 451 checks pass |
| Two real Windows users in Windows Sandbox | 56 of 56 pass |
| The real SAV window over damaged Steam files and damaged SAV data, in Windows Sandbox | 37 of 37 pass |
| The same installers with Smart App Control on | **Blocked by Windows**, both of them |

The installer test covers a refusal while SAV runs, a normal upgrade, an update
that fails before and one that fails after the renamed .NET file is written
(both put the old files back and leave no new one), a clean update, and the
uninstall. Upgrades by hand are stopped at four points: in the first language
folder, in the last, at the ownership mark, and at the uninstaller, the last file
written. Each time the program folder, the uninstall entry, SAV's registry key,
the shortcuts and the data are compared with what was there before. In one more
case a replaced file is held open so that it cannot be put back: the setup
reports that, and running the old setup again repairs it.

The in-app test covers a tampered download, two failed installs that are undone, one
that cannot be undone completely, and a clean update. In the third, SAV stays closed
and the setup file named in the message repairs the installation. In both tests, the user's real SAV, its data and Steam's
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
while a portable copy ran or another program held the database. With a backup held
by another program, or a file Windows would not let go, everything else was
deleted and the closing message said that not all of it was. A decoy Steam folder
and Steam's registry settings were the same before and after.

It also cancels upgrades by hand, before they start and in the middle, refuses the
setup its registry entry or its copy of the old files, and lets a first install
fail. Then it puts links in the way. With a language folder, a program file, a file
only an older version had, or the program itself replaced by a link, setup and
uninstall stopped with nothing changed; an update was tried with the folder only.
With the whole program folder a link, or not open to listing, setup stopped;
uninstall was not tried there. Files behind the links were the same before and
after. A link of the user's own in the program folder, under a name SAV does not
use, was left alone.

Last, the folder is changed after a setup has failed and before it puts 1.0.3 back.
A language folder or a program file becomes a link, by hand, in an update, and in a
silent update between two tries. The files behind the link were untouched, the
message named it, and SAV was not started. The same was done with a folder that can
no longer be examined, and with a first install that has to remove its files again
through a link: nothing was touched there either. A replaced file with the old size
and date but other content, and one that could not be read, were both reported as not
put back. Each time the setup worked again once the cause was gone. The old content
under another date counted as put back. With the setup's copy of 1.0.3 deleted, all of
it or one file, no file that was there before was deleted and each was reported; the
setup before this fix (`3ba8e19`) deletes them. In every such case SAV stays closed and
the message names the setup file, in a silent update too; when everything is back, SAV
starts again. The setup of `1dd9b8f` fails the cases that
matter here: it writes through the links, says the old version is back, and accepts
the file with other content.

A clean Windows Sandbox has Smart App Control on. It was turned off inside the
Sandbox, which is erased when it closes, because nothing without an
Authenticode signature could be tested there otherwise.

The late failure found a fault that 1.0.3's installer also has: the rest of the
language folder being written stayed on the new version, 11 files, even when the
lock was gone before the last retry. It is fixed, and the test was seen to fail
without the fix. Both update tests were run again after it.

### Hostile input, two Windows users, and the real window

The test program (`tools/security-test`) runs on the SAV libraries, .NET and
SQLite taken from the portable zip, and records the SHA-256 of the SAV and
SQLite files. All data in it is made up.

**Hostile input.** Steam account files that are oversized, 100,000 levels deep,
cut off, wrongly quoted, in the wrong encoding or full of control characters;
304,000 randomly damaged ones; damaged databases, backups, settings and update
files; and folder and file links pointing at somebody else's files. SAV did not
crash or hang, quoted none of the file's content in its messages, and changed
nothing behind the links that recovery, backup, settings and the updater
refuse. Two known behaviours were seen again: a single history row with an
impossible date hides the whole switch history, and the account store by itself
follows a folder link. SAV checks for that link when it starts, and asks.

**Killed 20 times.** When SAV encrypts records that were stored as plain text,
it then has to remove the old text from the file. A separate process was
stopped by force at that point, 20 times: five times each during the first
upgrade of an old database and during the repair of one old record, both before
the clean-up began and before the file was rewritten. Each time the old text
was still on disk after the kill, and the next start removed it from the
database, its log and new backups, with every record, field and history row
unchanged. An older backup is kept as it is, old text included. As a control,
the note that a clean-up is owed was deleted from a copy; the old text then
stayed. In one more case another program held the database during the last step:
SAV said that old text may remain and finished at the next start.

**Two Windows users.** Both were standard users made inside the Sandbox. User A
saved four accounts. User B could not list, read or change A's SAV folder, and
could not touch A's downloaded update even inside a folder open to everyone.
Then B was handed full copies of A's database. B could not decrypt any of its
ten private values; SAV showed the accounts as *Locked* and refused every save;
nothing in the copy changed. Back as A, every record read exactly in A's own
database, in the copy B attacked, and in the copy SAV keeps when B chooses
"start again on this machine".

**The real window.** SAV opened and stayed responsive over six damaged Steam
folders and a normal one, and changed no file in them. A crash note was forced: it held no name,
group, note, Windows user name or full SteamID, and neither did the diagnostic
report.

## Real Steam, kept apart from the numbers above

Three switches (offline to online, online to online, online to offline) and two
Steam restarts by hand, one online and one offline, were made with the user's real
accounts. SAV reported each switch as confirmed, Steam's own values agreed, and
Steam came back on the right account both times. They were made with the first
1.0.4 candidate, `3bbe693`. The changes made after it are listed above; none is in
the code that switches accounts, reads Steam or confirms a switch, so the switches
were not repeated. Details: `REAL_TEST_RESULTS.md`.

## Not tested

- **Real Steam switches with the final build**, for the reason just given.
- **A Windows administrator, or malware running as the same user.** SAV does not
  claim to stop either; see `THREAT_MODEL.md`.
- **Windows 10, or a second computer.** Windows 11 is the only system this version
  is known to work on. The Sandbox is a clean Windows, but of the same version, on
  the same computer, with an administrator account and no Steam.
- **A failed update from GitHub.** Failures were tested with local files only.

## After publication: one update from GitHub

On 2026-12-26 the published release was downloaded without signing in to GitHub. All
seven files were identical to the signed ones, and the signature was valid.

The installed 1.0.3 on the same Windows 11 computer was then updated from inside SAV,
with the user's real SAV data, after a backup. The user made every click.

| Check | Result |
|---|---|
| SAV's own result, as reported by the user | "Updated to version 1.0.4" |
| Installer record | `started:1.0.4`, then `installed:1.0.4` |
| Program files | all 422 identical to the signed 1.0.4 |
| SAV's database | byte for byte unchanged: 9 records, 31 history rows |
| Steam | kept running; its account list and the account it starts with unchanged |
| Downloaded setup | removed after the update |

This is one update on one computer. No account was switched in this test.
