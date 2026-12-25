# Test report -- SAV 1.0.4

2026-12-25. One Windows 11 computer, and a clean Windows Sandbox on it for the
installer. Simulated and real-Steam results are kept
apart. When this was written there was no real-Steam result for this version.

## What changed, and so what was tested

1.0.4 replaces the .NET runtime (10.0.15 to 10.0.16) and SQLite (3.53.4 to
3.55.0), and makes the installer delete program files that a new version no
longer has and put back every file after a failed update. The installer also
offers a desktop shortcut, and the uninstaller offers to delete SAV's own data.
No code that switches accounts, encrypts data, recovers a database or checks an
update was changed. All of it runs on the new components, so the
whole suite was run again.

## Results

| Check | Result |
|---|---|
| Unit and desktop tests, simulated Steam only | 846 of 846 pass (704 + 142) |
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

The recovery grid ran before that installer fix and the other installer
changes. It does not use the installer, and the code it tests is the same.

## Not tested when this was written

- **Real Steam switches with 1.0.4.** They were made with 1.0.3; see
  `REAL_TEST_RESULTS.md`.
- **A second Windows user opening the same data.** Covered by simulation only.
- **Windows 10, or a second computer.** The Sandbox is a clean Windows, but of
  the same version, on the same computer, with an administrator account and no
  Steam.
- **An update downloaded from GitHub.** Not possible before publication.
