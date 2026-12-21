# Release checklist for v1.0.0

**Used for 1.0.0, released 2026-12-18.** The evidence for each item is in
`docs/REAL_TEST_RESULTS.md`, rounds 3-14. Two items did not close as written,
and are recorded here rather than ticked:

- "All six accounts switched while every one of them is online" was
  **withdrawn by the user's decision** that SAV must never ask a user to take an
  offline account online. Offline switches are verified another way instead
  (`OfflineSessionVerified`, rounds 5-5c).
- "Steam Guard still enabled on each account" was confirmed for **one**
  account, the one that did the most switching (round 9). The other accounts
  were not checked.

The boxes below are kept as they were written for 1.0.0, unticked. **Do not use
them for a new release:** the first one asks for accounts to be online, which
SAV must never require. For 1.0.3 and later see `RELEASE_SIGNING.md` and the
gates in `TEST_REPORT_1.0.3.md`.

## Must pass first

### Needs the user — cannot be done without them

- [ ] **All six accounts switched and verified while every one of them is
      online.** Round 3 covered the three that were online (7 of 7 switches
      verified). The other three are flagged `WantsOfflineMode=1` and can
      never populate `ActiveUser`, so a switch to one of them cannot be
      verified the usual way. That is a property of those accounts, not a
      defect, and it must be stated in the release notes rather than hidden
      by a passing number.
- [ ] **Retention across a Windows restart.** Sign in, restart Windows, check
      SAV still reports the same active account and Steam does not ask to
      authenticate.
- [ ] **Retention across a full power-off**, which is not the same test: a
      restart can leave fast-startup state behind.
- [ ] **Adding a further account** and switching to it, to show the capacity
      claim is not limited to the accounts that happen to exist today.
- [ ] **Confirm Steam Guard is still enabled** on each account, in the Steam
      client. SAV issues no command that could change it and never has, but
      that is reasoning about what SAV wrote — it is not a verification, and
      it must not be reported as one.
- [ ] **Approval before buying a code-signing certificate.** Without one the
      installer is unsigned and SmartScreen will warn on first run. The
      release notes must say so plainly. **Never claim the executable is
      signed when it is not.**

### Can be done without them

- [ ] Recovery grid green: 1,152 rows, 0 failures, 0 hollow passes
- [ ] Unit suite green, run three times (it has caught a parallelism race)
- [ ] `prototype\Run-Tests.ps1` green
- [ ] `dotnet list package --vulnerable --include-transitive` clean
- [ ] Identifier guard clean, **including the screenshots**, which it cannot
      scan automatically. Every shipped screenshot must come from a `--mock`
      run. There are 13 it has always skipped; check them by eye and record
      that you did
- [ ] A focused review of whatever changed since the last one

## Packaging

- [ ] Version bumped 0.9.0 → 1.0.0 in one place, and the About screen checked
      by rendering it rather than by reading the constant
- [ ] Clean build from a clean tree: delete `bin` and `obj` first, because a
      stale DLL has already made a revert-check lie in this project
- [ ] Portable zip, source zip, documentation zip, installer
- [ ] **Extract each archive into an empty directory and run the result.**
      Not "the zip was produced" — run it
- [ ] SHA-256 for every artifact, in `SHA256SUMS.txt`, and verify them by
      re-hashing from the written file rather than from the build step

## Upgrade and uninstall

- [ ] Install v0.9.0, use it enough to create `accounts.db` with aliases,
      groups and notes, then install v1.0.0 over it. **The database, the
      settings file and every alias, group, note, colour and favourite must
      survive.** This is the test that matters most to a user
- [ ] Uninstall and confirm what is left behind. The user's data should
      survive an uninstall, and the uninstaller should say so rather than
      silently keeping or silently deleting it
- [ ] Confirm no elevation is requested at any point

## Scan every artifact for private information

- [ ] No Steam identifier, account name or persona name in any file in any
      archive — including the screenshots, the documentation and the source
- [ ] No `accounts.db`, no `settings.json`, no `errors.log`, no scratchpad
      file, and nothing from `%LOCALAPPDATA%\SteamAccountVault`
- [ ] No absolute path containing the developer's user name
- [ ] The diagnostic report template carries no account data

## Documentation

- [ ] README EN + AR, user guides EN + AR
- [ ] `KNOWN_LIMITATIONS.md` current, including exactly what DPAPI covers
      (aliases, groups, notes) and what it does not
- [ ] the maintainer's reference-image comparison (`docs/reference/COMPARISON.md`, not published) current, including both deliberate
      deviations from the reference images: no "Ready Accounts" count, and no
      DPAPI claim in the footer
- [ ] `REAL_TEST_RESULTS.md` updated with the final round, real results kept
      strictly separate from simulated ones
- [ ] Final screenshots from a `--mock` run: English and Arabic, dark and
      light, cards, list and table, the edit dialog, the groups dialog, the
      switching screen, diagnostics, settings, and the locked state
- [ ] Release notes that state plainly: what was verified against real Steam
      and what was not, that the build is unsigned, and what the offline-mode
      accounts mean for verification

## Never, in any release

- Do not report a switch as successful unless `ActiveUser` matched exactly
- Do not total simulated and real results together
- Do not claim the executable is signed unless it genuinely is
- Do not claim more encryption than there is: aliases, groups and notes only
- Do not ship a screenshot that has not been through the identifier check
