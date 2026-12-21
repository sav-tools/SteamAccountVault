# Test report: SAV 1.0.3

1.0.3 adds signed in-app updates, prepares the project for publication, and
fixes the seven findings of an independent pre-release review
(`AUDIT_REPORT_1.0.3.md`, part 2). Those fixes change how a switch is verified
and cancelled and how old plain text is cleared from the database.
Authentication handling, online/offline preferences, the encryption itself, the
database format and the recovery code are unchanged from 1.0.2.

All results below come from one Windows 11 machine (10.0.26300). Simulated
and real results are kept apart: everything in this report is automated or
isolated. The real-Steam results are in `REAL_TEST_RESULTS.md`.

> **Since this report was written (2026-12-21).** The report below describes the
> state before the real tests and before signing. Afterwards:
>
> - the exact installer that was later signed upgraded the real 1.0.2
>   installation; 422 of 422 program files matched and all account records,
>   history and settings were unchanged;
> - three real switches were verified (online to online, online to offline,
>   offline to online), and Steam came back to the same account after being
>   closed and reopened by hand in both modes;
> - the release was signed with key 1, and the signature and checksums verify;
> - the CI workflow passed on GitHub for the release commit.
>
> Still not tested: an update from a published GitHub release, cancelling a
> switch or a failed registry write with real Steam, Windows 10, and any second
> machine.

## Summary

| Gate | Result | Notes |
|---|---|---|
| Unit tests | **704 pass** | after the last code change |
| Desktop tests (view models, real STA thread, real SQLite) | **142 pass** | |
| Same 846 tests in the clean public copy, on its own | run on the final commit | proves the published tree builds and tests without any excluded file |
| PowerShell reference suite | **50 pass** | |
| Recovery grid | **1,152 of 1,152 rows, no record lost** | six passes, each in its own process |
| Locked restore into an empty package folder | **pass** | the package-signature trust list works on a fresh machine |
| `dotnet list package --vulnerable --include-transitive` | **none** in any of 13 projects | |
| Revert-checks on the updater's guards | **12 of 12 go red** | each guard removed in turn; see below |
| Revert-checks on the two reviews' fixes | **45 of 45 go red** | see below |
| Approved trust pinned | **pass** | repository `sav-tools/SteamAccountVault` and both keys pinned by a test; one changed character of key 1's id turns it red |
| Isolated end-to-end update test | **30 of 30 pass** | real installer, real signed synthetic release, isolated test identity; re-run after the pin |
| Normal upgrade from 1.0.2, then uninstall | **27 of 27 pass** | run on the review candidate, and again on 2026-12-21 on the build made from the public repository; isolated test identity |
| Update card renders, English and Arabic | 16 renders reviewed | `docs/screenshots/` |
| Privacy gate self-test | **11 of 11** | every rule proven to fire on a planted value |
| Privacy gate, public copy and release candidate | **pass** | `docs/PRIVACY_REPORT_1.0.3.md` |
| Release checksums | all four verify | `SHA256SUMS.txt` beside the artifacts |

## Update tests, against the brief's list

| Required | Covered by |
|---|---|
| Valid signatures | `A_manifest_signed_by_the_pinned_key_verifies`, `A_newer_signed_release_is_offered` |
| Invalid signatures and hashes | `Changing_any_single_byte_of_the_manifest_breaks_the_signature`, `A_signature_over_the_raw_bytes_without_the_domain_label_does_not_verify`, `Missing_or_malformed_signature_files_are_refused`, `A_bad_signature_makes_the_release_invalid_and_offers_nothing`, `A_package_whose_bytes_do_not_match_the_signed_hash_is_never_staged`, `A_malformed_hash_is_refused` |
| Wrong size, product, channel, architecture | `A_download_of_the_wrong_length_is_refused`, `A_package_length_outside_the_limits_is_refused`, `Wrong_product_is_refused`, `Wrong_channel_is_refused`, `Wrong_architecture_is_refused` |
| Unknown keys | `A_valid_signature_by_a_key_that_is_not_pinned_is_refused`, `A_pinned_key_id_paired_with_a_different_key_is_refused`, `A_pinned_key_on_another_curve_is_refused`, `With_no_pinned_keys_nothing_verifies`, `The_shipped_configuration_is_exactly_what_the_user_approved`, `Every_shipped_key_is_a_P256_key_whose_id_is_derived_from_it` |
| Version comparison and downgrade | `Versions_compare_as_numbers_not_strings`, `Anything_but_a_plain_stable_version_is_refused`, `An_older_release_is_never_offered`, `A_release_older_than_one_already_accepted_is_stale`, `A_manifest_for_another_version_found_under_a_newer_tag_is_refused`, `Drafts_and_prereleases_are_ignored_and_the_highest_stable_wins_numerically` |
| Cancelled and interrupted downloads | `A_cancelled_download_removes_its_partial_file`, `An_interrupted_download_removes_its_partial_file`, `A_download_that_stops_sending_times_out`, `Cancel_stops_a_check_and_a_download_and_leaves_nothing_staged`, `A_download_that_loses_the_connection_is_offline_and_retry_resumes_the_download` |
| Unsafe file names and redirects | `A_package_file_name_other_than_the_exact_expected_one_is_refused`, `A_redirect_anywhere_else_is_refused`, `A_redirect_with_no_location_is_refused`, `A_redirect_loop_stops_after_the_limit`, `The_production_handler_does_not_follow_redirects_on_its_own`, `Asset_urls_are_built_from_the_pinned_repository_not_taken_from_the_response` |
| Replacement of staged packages | `A_staged_installer_replaced_after_download_is_refused_at_handoff`, `While_the_handoff_lease_is_held_the_installer_cannot_be_written_renamed_or_deleted`, `A_staging_folder_that_is_a_junction_is_refused`, `The_staging_folder_is_restricted_to_the_user_and_system_with_nothing_inherited` |
| Installation failure, rollback and recovery | `An_update_is_judged_by_the_running_version_and_the_installers_own_record` (12 cases), `A_power_cut_mid_copy_is_unknown_even_when_the_new_version_runs`, `Still_running_the_old_version_means_the_update_was_not_applied`, `Running_neither_version_is_unknown_never_success`, `An_installer_windows_will_not_start_releases_the_file_clears_the_note_and_changes_nothing`; and end-to-end scenarios B and B2 below |
| Preservation of application data | `Updating_never_touches_anything_outside_its_own_folder`, `A_settings_file_written_by_102_loads_with_daily_checks_off`; end-to-end baselines below |
| A desktop test for every user-facing state | `UpdateCardTests`: not configured, up to date, available, downloading, confirm, link only, offline, error, invalid, portable, cancelled, rejected download, handoff blocked by a switch, handoff failure, and the three start-up outcomes; plus binding, markup and both-languages checks |
| Critical negative tests catch their failure | the revert-checks below |

### Revert-checks

Each guard was removed or weakened in the source, the suite was run, and the
change was restored in a `finally`. A check counts only when a `Failed!` line
appears. All twelve went red:

RU1 key id must match the pinned key; RU2 redirect host allowlist; RU3 hash
re-check at handoff; RU4 hash check after download; RU5 stale release; RU6
manifest must match its release; RU7 drafts ignored; RU8 exact package file
name; RU9 switch gate at the final press; RU10 switches refused after
handoff; RU11 "Succeeded" requires the installer's completion record; RU12
an old package is removed at start-up while a fresh one is kept.

RU1 first stayed green: its test used a mislabelled key that failed earlier,
for a different reason. The test was fixed to reach the key-id re-check, and
then went red.

### Tests and revert-checks for the independent review's findings

The tests were written first and run against the unfixed code, where 29 of
them failed (and 2 of the PowerShell ones). After the fixes, each fix was taken
out in turn in a scratch copy of the source, and the tests were run again.

| Finding | Tests | Fixes taken out, all red |
|---|---|---|
| F1, F2 | `ScrubCompletionTests` | the final checkpoint; the owed note at migration, repair and "start again"; the one-time scrub; recording completion; scrubbing after a rename, link, merge or delete |
| F3 | `VerifierTests`, `prototype/Run-Tests.ps1` | process id in the run; an untrusted reading ends the run; the wait starts again |
| F4 | `OfflineSessionEvidenceTests`, `VerifierTests`, `CoordinatorTests` | the five-second slack; the whole-second allowance (both directions); the comparison with the earlier record; an equal record; the start time of the verified process |
| F5 | `RedirectedStagingTests` (real junctions, temporary folders) | the check on each folder; start-up, sweep, delete, note read, note clear, write, prepare |
| F6 | `CoordinatorTests`, `SwitchRenderingTests` | restoring on cancel; not restoring under a running Steam; the check before the write |
| F7 | `UpdateServiceTests`, `UpdateCardTests` | refusing an unreadable record; not overwriting it; refusing after a failed write; carrying and showing a lost record |

Three first stayed green. Two tests were not specific enough and were
tightened. The third was the test machine: the shell used for development sees
a private copy of the folder temporary files live in, where writing through a
junction fails by itself. With temporary folders on another drive it is red.

Two old fixtures put a login record one second *before* the client's start and
called it "the same second". They passed only because of the slack that was the
defect, and now use the same second.

The follow-up review added two points (`docs/AUDIT_REPORT_1.0.3.md`, part 3):

| Point | Tests | Fixes taken out, all red |
|---|---|---|
| H1 | `SelectionWriterTests` (the real writer and coordinator over values in memory), `SwitchRenderingTests`, `prototype/Run-Tests.ps1` | reporting the undo; using that report; reading back; recognising "unchanged"; "cannot read" is not "put back"; a missing key is an error |
| H2 | `HiddenMetadataTests` (real NTFS permissions on temporary files), `UpdateServiceTests` | the attribute check on folder, history and note; a refused query is not "ours"; each required field; a clean-up that cannot list |

Not covered by a test: the few lines that connect the writer to the Windows
registry, and the flush to the drive, which only a power cut could show.

## Isolated end-to-end update test (`tools/E2E-Update.ps1`)

Two builds with a separate **test identity** (own program folder, data
folder, registry keys and mutex; always the mock Steam adapter) are built
from the committed tree. The newer one is signed with a throwaway key made
outside the repository, and the real installer is driven through the real
update card.

| Scenario | Expected | Result |
|---|---|---|
| C: tampered package | refused, nothing installed | pass |
| B: a file is held open so the install fails, and the restore is blocked too | outcome **Unknown** (never "success"), installer record `restore-failed`, program folder byte-identical afterwards | pass |
| B2: the install fails, the restore succeeds | outcome **NotApplied**, record `restored`, program folder byte-identical afterwards | pass |
| A: a clean update | outcome **Succeeded**, record `installed:1.0.4`, new version running | pass |
| Uninstall of the test identity | removed | pass |
| The user's real install, data, uninstall key, app key and Steam login settings | byte-identical before and after | 5 of 5 |

30 of 30 checks passed on development commit `8282d80`, after the approved
repository and keys were added. This test and the upgrade test below are run
again from the final public commit, which includes the review's fixes, and the
release is signed only if both pass. (The script holds 30 checks; an
earlier draft of this report said 33, which was a miscount.) The test builds
trust a throwaway test key, not the release keys, so this run proves the
installer and updater paths, not the pinned keys; those are covered by the
unit tests and, after publication, by the live update test. The packaging
change before it (documents taken from the public copy, plus
`THIRD_PARTY_NOTICES.md`) adds no code path. Its generated uninstall and
rollback lists were checked to include all five documents.

## Upgrade from 1.0.2 (`tools/upgrade-test/`)

1.0.2 has no updater, so everyone moving to 1.0.3 runs the 1.0.3 `Setup.exe`
over 1.0.2 by hand. That path is the installer's normal mode, which the update
test above does not use. It was run separately, under the same test identity:
the `v1.0.2` tag's installer script, with only its two names changed, over the
released 1.0.2 files; then the current script over the release candidate's
files. Both installers ran silently, so neither installed program was ever
started.

| Step | Checked | Result |
|---|---|---|
| A: install 1.0.2 | exit 0; version 1.0.2; uninstall entry and install location; the folder holds exactly the 1.0.2 files | pass |
| B: run 1.0.3 while the 1.0.2 program is in use | refused with exit code 2; folder and uninstall entry unchanged | pass |
| C: run 1.0.3 normally | exit 0; version 1.0.3; the folder holds exactly the 1.0.3 files (both new files present, nothing stale); no update record written; Start menu shortcut present; files in the data folder unchanged | pass |
| D: uninstall | entry, program folder and Start menu folder removed; files in the data folder kept | pass |
| The user's real install, data folder, uninstall entry, app key and Steam login settings | digests identical before and after; no SAV process started or stopped | pass |

The script holds 27 checks; an earlier draft of this report said 25, which was
a miscount.

The 1.0.3 files are a superset of 1.0.2's (two added, none removed), so an
upgrade cannot leave a file behind that the 1.0.3 uninstaller does not know.

## Release candidate checks

These were made on the review candidate. The published files are built again
from the public repository, and the checksum, privacy and signature checks are
repeated on them before they are signed off.

- Built by `tools\package.ps1`. The review candidate was built before the
  keys were pinned; the published build is made afterwards, inside the public
  repository, and signed with key 1.
- The source and documentation zips are built from the public copy. Their
  entries were listed; none of the excluded maintainer files is present.
- The portable zip carries `README.md`, `README_AR.md`,
  `KNOWN_LIMITATIONS.md`, `LICENSE` and `THIRD_PARTY_NOTICES.md`.
- `SHA256SUMS.txt` verifies against all four files.
- The single-instance mutex and activation message have the same names as
  in 1.0.2, so 1.0.2 and 1.0.3 recognise each other.

## Not tested, and why (when this report was written)

The first, third and seventh points below have been done since; see the note at
the top.

- **Installing over the user's real 1.0.2 install, under the real identity.**
  That writes the user's own registry keys and program folder, and needs their
  approval. Under the test identity, the installer's normal mode (install,
  upgrade from 1.0.2, refusal while in use, uninstall) and its update mode
  (scenarios A, B, B2 and C) were both run. The real upgrade is the
  approval-gated step after signing. Neither test started an installed 1.0.2
  or 1.0.3 program and opened real data with it.
- **A live update from GitHub.** The repository and keys are approved and
  pinned, but nothing is published yet, so no installed copy has fetched a
  real release. That is the controlled live test after publication.
- **The CI workflow.** There is no remote, so it has never run on a hosted
  runner. Its steps are the same commands run here.
- **Single-instance behaviour of the 1.0.3 build.** Not re-run: the code is
  unchanged since it was verified for 1.0.2, apart from the names moving into
  one class with the same values.
- **The read-only real-Steam integration tests.** They are opt-in and read
  nothing the updater touches.
- **Windows 10**, other display scalings, and any second machine.
- **A real switch with the changed verification, offline evidence and cancel
  handling.** They were tested against a simulated Steam. The recorded trails of
  earlier real switches contain nothing the new rules would refuse, but that is
  not the same as a new real switch, which needs the user's approval.
- **A real power cut or killed process during the first encryption.** The tests
  copy the database at the instant a kill would leave it.
- **Steam itself after an update.** The installer never touches Steam, and
  the end-to-end test showed Steam's login settings byte-identical, but no
  real switch was made after an update.
