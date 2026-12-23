# Test report -- SAV 1.0.4

2026-12-23. One Windows 11 computer. Simulated and real-Steam results are kept
apart. When this was written there was no real-Steam result for this version.

## What changed, and so what was tested

1.0.4 replaces the .NET runtime (10.0.15 to 10.0.16) and SQLite (3.53.4 to
3.55.0), and makes the installer delete program files that a new version no
longer has and put back every file after a failed update. No code that switches accounts, encrypts data, recovers a database
or checks an update was changed. All of it runs on the new components, so the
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
| Installer over the released 1.0.3 files, separate test identity | 42 of 42 pass |
| In-app update from the released 1.0.3 code (.NET 10.0.15), separate test identity, throwaway key, releases read from a local folder instead of GitHub | 30 of 30 pass |

The installer test covers a refusal while SAV runs, a normal upgrade, an update
that fails before and one that fails after the renamed .NET file is written
(both put the old files back and leave no new one), a clean update, and the
uninstall. The in-app test covers a tampered download, two kinds of failed
install, and a clean update. In both, the user's real SAV, its data and Steam's
login settings were compared before and after and had not changed.

One .NET file has its build number in its name, so it changes with every
runtime update. The upgrade test finds the old one left behind when the new
clean-up is taken out, and finds nothing when it is in.

The late failure found a fault that 1.0.3's installer also has: the rest of the
language folder being written stayed on the new version, 11 files, even when the
lock was gone before the last retry. It is fixed, and the test was seen to fail
without the fix. Both update tests were run again after it.

The unit tests, the PowerShell suite and the recovery grid ran before that
installer fix. They do not use the installer.

## Not tested when this was written

- **Real Steam switches with 1.0.4.** They were made with 1.0.3; see
  `REAL_TEST_RESULTS.md`.
- **A second Windows user opening the same data.** Covered by simulation only.
- **Windows 10, a second computer, or a clean Windows installation.**
- **An update downloaded from GitHub.** Not possible before publication.
