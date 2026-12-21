# Final Test Report

Version 0.9.0 · 2026-12-07

> **Historical.** Written for 0.9.0 on 2026-12-07 and kept as it was. For
> 1.0.0 see `CHANGELOG.md`, `docs/KNOWN_LIMITATIONS.md` and
> `docs/REAL_TEST_RESULTS.md`.

**Simulated and real results are reported separately and are never added
together.** The previous attempt reported "28 passed" from a pure mock while the
product's core feature was unimplemented; this document is structured so that
cannot happen.

---

## 1. Automated tests — no real Steam

`tools\build.ps1 test` → **105 passed, 0 failed.**

| Group | Covers |
|---|---|
| VDF parser | both Valve schemas, unknown-key preservation, malformed input, 10,000-account files |
| Switch mutation | marker flipping, legacy-marker maintenance, never inventing `MostRecent`, absent-key insertion, error paths, marker-only diff guard |
| Identity | conversion both ways; converting an AccountID where a SteamID64 belongs **throws** |
| Verification state machine | stale pid and account, startup gap not mislabelled, persistent zero, identity mismatch, `SteamDidNotStart`, torn readings, reused pid, offline-mode paths |
| Coordinator | preflight, dry-run inertness, concurrency refusal, every outcome, restore on adapter failure, no exception-message leakage |
| Account store | round trips, duplicate detection across Unicode forms, validation, bidi-override rejection, batch atomicity, history, persistence, capacity |
| Diagnostics | no full identifier, no account name, precise redaction that does not eat the client build |
| Recovery | real induced failures on real files (see §3) |

### Capacity, measured

| Accounts | VDF parse | VDF mutate | DB insert | DB list | Indexed lookup |
|---|---|---|---|---|---|
| 100 | 2.6 ms | 7.2 ms | 39 ms | 0 ms | — |
| 1,000 | 25.6 ms | 92.2 ms | 77 ms | 5 ms | — |
| **10,000** | **239 ms** | **736 ms** | **152 ms** | **43 ms** | **0.22 ms** |

Linear. **No artificial account limit exists.**

### Stress
1,000 sequential marker mutations: **1.1 s (1.13 ms/op), 0 unsafe, 0 mismatches.**

---

## 2. Real Steam — read-only

7 integration tests, **skipped unless** `SAV_RUN_REAL_STEAM_TESTS=1`. With it
set: **7 of 7 pass** against the live client, including the round-trip safety
gate on the real `loginusers.vdf` and a dry run proving inertness by file mtime.

CI must never set that variable.

---

## 3. Recovery — real induced failures

15 tests that damage **real files on disk**, not mocks.

> **Correction.** An earlier revision of this report presented the table below
> as evidence that SAV recovers from a damaged database. It did not establish
> that. Every row exercised `RecoveryEngine` directly, and at the time nothing
> in the application ever constructed one — so the engine passed its tests while
> the shipped application still opened the database with `ReadWriteCreate` and
> silently recreated a missing one. The rows were true about the engine and
> misleading about the product.
>
> The engine is now invoked at startup, before the store is opened
> (`StartupRecovery`), with a SQLite-aware validator rather than the default
> "file is non-empty" one, and the application takes a real backup of its own
> database through SQLite's backup API. Those additions carry their own
> real-file tests, listed after the table.

| Scenario | Expected | Result |
|---|---|---|
| Zero-byte primary (interrupted write) | damaged, backup usable | **Pass** |
| Missing primary, backup present | **not** treated as fresh install | **Pass** |
| File locked by an open exclusive handle | reported as locked, not corrupt | **Pass** |
| Backup also damaged | nothing changed, nothing worsened | **Pass** |
| No backup at all | stops, explains, reassures about Steam | **Pass** |
| Symbolic link on the file | refused | **Pass** |
| Symbolic link on a parent directory | refused | **Pass** |
| Two restores within one second | both succeed, two distinct copies kept | **Pass** (regression for B15) |

This approach found B15 — a quarantine filename collision no mock would have
surfaced.

### 3a. Backup and startup recovery, as the application actually runs them

Real temporary databases on disk, no mocks:

| Scenario | Expected | Result |
|---|---|---|
| Backup captures records still held in the WAL sidecar | all records present | **Pass** |
| Backup leaves no `.tmp` staging file | none | **Pass** |
| Backup overwrites an earlier one | newest contents | **Pass** |
| Truncated 4 KB database | **not** intact (the engine's default validator would pass it) | **Pass** |
| Missing / zero-byte file | not intact | **Pass** |
| Missing database with a backup | `PrimaryMissingBackupPresent`, never `Fresh` | **Pass** |
| Corrupt database with a good backup | restores, keeps the damaged original | **Pass** |
| Genuinely new install | `Fresh` | **Pass** |

Writing these found a defect that only real files expose:
`Microsoft.Data.Sqlite` pools connections, so disposing the backup's
destination connection did **not** release the file handle and the move into
place failed with a sharing violation. Pooling is now disabled on both
short-lived connections. A mocked filesystem would have reported success.

---

## 4. Real Steam — live switching

**19 real switches**, with the user's approval and in his presence.
Full detail in [`REAL_TEST_RESULTS.md`](REAL_TEST_RESULTS.md).

| Measure | Result |
|---|---|
| Online accounts verified in the full cycle | **6 / 6** |
| Typical switch, end to end | **9.2 – 9.9 s** |
| Graceful shutdown (steam + 7 helpers) | **3.9 – 4.7 s** |
| Steam Guard prompts | **0** |
| Credentials handled by SAV | **0** |
| Corruption incidents | **0** |
| Offline-flagged accounts verified | 0 / 6 — correctly reported unverified, never as success |

**8 of 9 required capabilities verified against real Steam.** The ninth —
failure without corrupting Steam's data — is partly verified: nothing was
corrupted across 19 switches, but no failure was deliberately induced against
Steam's own files.

---

## 5. Release verification

| Check | Result |
|---|---|
| All three zips build | **Pass** |
| `SHA256SUMS.txt` verifies | **3 of 3** |
| Portable extracts to a clean directory | **Pass** — 414 files, exactly one executable at root |
| **Extracted portable actually runs and renders** | **Pass** |
| Source zip free of `bin`/`obj` | **Pass** — 86 files, none |
| Source zip free of databases | **Pass** |
| Source zip free of real identifiers | **Pass** — zero |

### Installer, tested end to end

| Check | Result |
|---|---|
| Builds (per-user NSIS, no elevation) | **Pass** — 43.9 MB |
| Silent install | **Pass** — 417 files, 142.4 MB |
| README, Arabic README, limitations, licence installed | **Pass** |
| **Installed application runs and renders** | **Pass** |
| Start Menu shortcuts created | **Pass** — 2 |
| Silent uninstall | **Pass** |
| **Files left behind after uninstall** | **0** |
| Registry keys removed | **Pass** — both |
| Start Menu folder removed | **Pass** |
| Pre-existing installs on the machine disturbed | **None** |

Two defects were found by running this cycle rather than reading the script: the
installer shipped without its documentation (B17), and the first uninstaller left
**157 files** behind because it did not remove the thirteen satellite culture
folders (B18).

The earlier 0.3–0.5.1 line shipped builds whose own notes said execution
"remains unverified". These were run.

---

## 6. Dependency scanning

`dotnet list package --vulnerable --include-transitive` — clean across all
projects. The scan found a real **high-severity** CVE during development
(GHSA-2m69-gcr7-jv3q); since that advisory names no patched package, a test
asserts the SQLite **engine** actually loaded is ≥ 3.50.2. Currently **3.53.4**.

---

## 7. Not tested

- Windows 10, and any machine other than the one development PC.
- More than six accounts as real Steam sessions.
- Retention across a Windows restart.
- Switching while Steam is mid-update.
- Recovery of a damaged **Steam** file (SAV does not write Steam's files by default).
- Long-term behaviour as Valve ships client updates.
- No fuzzing, no penetration testing, no independent review.
