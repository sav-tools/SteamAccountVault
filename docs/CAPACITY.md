# How many accounts SAV handles

Three different numbers get called "how many accounts" and merging them is how
a tool ends up promising something it cannot deliver. They are kept apart here
deliberately, and the release notes must use these words.

Sections 1 and "What encryption costs" were measured on 2026-12-13. Sections 2
and 3 were updated on 2026-12-21.

## 1. Account records SAV stores — unbounded

Records are rows in SAV's own SQLite database: the alias, group, colour,
notes, favourite and archived flags, and the Steam account name and id they
refer to.

**Measured at 10,000 records**, with linear insert time
(`fixture_capacity_10000`, `docs/FEASIBILITY_REPORT.md` §6). There is no
built-in limit, and nothing about a record depends on Steam.

That measurement was taken **before the metadata was encrypted**, and its
"no degradation in listing" finding no longer holds: listing is now linear
in the record count, at roughly 0.46 ms each. The table in the next section
is the current number and supersedes it.

A record survives Steam forgetting the account. The interface shows such an
account as *Previously Remembered*, with the Switch button disabled and an
offer to sign in through the official client instead.

### What encryption costs, measured 2026-12-13

Encrypting the metadata made two operations linear in the number of records,
because each record needs three DPAPI calls (alias, group, notes) and DPAPI
is a system call. Measured on this machine against databases built from a
copy of SAV's own schema, every field verified identical afterwards:

| Records | Migrating open (once, on upgrade) | Ordinary open | `List()` |
|--------:|----------------------------------:|--------------:|---------:|
| 16      | 66 ms                             | 2 ms          | 7 ms     |
| 108     | 128 ms                            | 2 ms          | 51 ms    |
| 1,008   | 711 ms                            | 3 ms          | 478 ms   |
| 5,008   | 3,265 ms                          | 3 ms          | 2,291 ms |
| 20,008  | 13,176 ms                         | 3 ms          | 9,243 ms |

Read this way:

- **Opening an already-migrated database is flat at 2–3 ms** at every size.
  The per-record cost is in reading the rows, not in opening the file.
- **`List()` costs about 0.46 ms per record.** This is paid on startup and
  on an explicit Refresh. It is **not** paid by the five-second poll, which
  works over the already-decrypted list and never calls `List()`.
- **The migration costs about 0.66 ms per record, once.**

At the sizes this tool is actually for — Steam remembers a handful of
accounts — these are invisible: 30 records is about 14 ms. The honest upper
bound is that the interface stays comfortable into the **low thousands** of
records and becomes visibly slow beyond roughly ten thousand. Nothing
refuses to work; it simply takes the time in the table.

**There is still no built-in limit**, and this was re-checked rather than
assumed: the only `Take(...)` calls over accounts in the application are the
tray menu's quick-switch shortlist (eight entries: active account first,
then favourites, then most recently seen — the main window lists every
account) and a demo-only code path. No query, view or store method caps the
number of records.

## 2. Accounts Steam remembers on this machine — Valve's business, not SAV's

SAV can only switch to an account Steam itself still has a remembered session
for. That list lives in Steam's `loginusers.vdf`, Steam maintains it, and
Steam decides when an entry expires. SAV never writes it.

**On the test machine: 9**, on 2026-12-18. That is an observation of one
machine, not a capability. Session retention is Valve's behaviour and can change in any client update, which is why no part of SAV
promises "unlimited remembered sessions" (`docs/STEAM_COMPATIBILITY_RESEARCH.md`).

## 3. Accounts a switch has actually been **verified** to reach — at least 7

This is the only number backed by evidence, and it is the smallest.

A switch counts as verified in one of two ways:

- **Online:** `ActiveProcess\ActiveUser` reports the requested account id, on
  consecutive stable reads, with a live process id.
- **Offline:** Steam wrote a new login record for the requested account in this
  session, and no other account has a newer one. An account that starts in
  offline mode never populates `ActiveUser`, so this is the evidence there is.

Anything else is reported as unverified, or as needing authentication, never as
a success.

The seven are three online accounts (round 3), one that starts offline (round
5b), the seventh and eighth accounts, added through the official client (rounds
12 and 13), and the ninth, verified offline with 1.0.3 on 2026-12-21. See `docs/REAL_TEST_RESULTS.md`. The other remembered accounts were
not counted here, because no recorded round shows a verified switch to them; it
does not mean such a switch failed.

SAV never changes an account's offline preference, and never asks you to.

## Saying it in one line

> SAV stores an unlimited number of account records. It can switch to any
> account Steam still remembers on the computer it runs on. On the one machine
> it was tested on, Steam remembered 9, and verified switches are recorded for
> at least 7 of them.
