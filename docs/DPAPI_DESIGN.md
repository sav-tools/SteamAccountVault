# Encrypting SAV's own metadata at rest

Status: **implemented 2026-12-12.** The sections below are the design as it
was written beforehand; where the implementation diverged, a note says so and
why. What actually shipped:

- `IDataProtector` / `DpapiProtector` — `ProtectedData` at `CurrentUser`
  scope, with fixed entropy. The interface exists so failure is testable;
  DPAPI itself cannot be asked to fail.
- `MetadataProtection` — marker `dpapi1:`, and the alias index as an
  **HMAC-SHA256 under a random per-database key**, stored inside the database
  so it travels with a backup.
- Schema version 2, migrated inside one transaction, followed by a
  `wal_checkpoint(TRUNCATE)`, a `VACUUM` and a second checked checkpoint, so the
  pre-upgrade plaintext does not survive in the file's free pages. (The second
  one was missing until 1.0.3; without it the main file keeps those pages while
  SAV is open.) That this work is owed is recorded in the same transaction as
  the encrypted rows, and cleared only when all of it has succeeded. `secure_delete=ON` covers deletions
  from then on.
- `MetadataProtectionState` with **four** values, not a bool — see the note at
  the end of this file, which is the one place the design was outright wrong.
- `StartAgainOnThisMachine`, surfaced in Settings only when it applies.

Original preamble follows. Written before touching code because
the risky part is not the encryption — it is keeping backup, recovery and
upgrade working, and those are the most heavily audited parts of this project.

## What is worth encrypting, and what is theatre

| Column | Where else it exists | Encrypt? |
|---|---|---|
| `account_name` | Steam's own `loginusers.vdf`, plaintext, same machine | **No** |
| `steam_id64` | Steam's own files, plaintext, same machine | **No** |
| `alias` | SAV only. User-authored, may be a real name | **Yes** |
| `group_name` | SAV only. User-authored | **Yes** |
| `notes` | SAV only. Free text, the user may put anything here | **Yes** |
| `color`, `favorite`, `archived`, dates | Not sensitive | No |

Encrypting the Steam-derived columns would look thorough and protect nothing:
anyone who can read `accounts.db` can read `loginusers.vdf` beside it, where
Steam keeps the same values in the clear. Claiming protection there would be
the same kind of false claim as the reference image's DPAPI footer.

## What DPAPI actually buys

`ProtectedData` with `DataProtectionScope.CurrentUser` ties the ciphertext to
the Windows user account. It protects against:

- another user on this machine reading the file
- the file turning up somewhere else — a copied backup, a synced folder, a
  disk pulled out of the machine

It does **not** protect against code running as the user. Anything that can
run as them can call `Unprotect` just as SAV does. That limit must be stated
in `KNOWN_LIMITATIONS.md` in those words, or the feature misleads.

## The unique index is the real design problem

`alias_key` is `Alias.Normalize(FormKC).ToUpperInvariant()` and carries
`ux_accounts_alias_key`. Encrypting `alias` while leaving `alias_key` in the
clear would protect nothing — the key is the alias, uppercased.

So `alias_key` becomes **HMAC-SHA256 of the normalised alias**, under a random
32-byte key generated once per database and stored DPAPI-protected. Uniqueness
still works, because the HMAC is deterministic. A plain hash would not do:
aliases are short and guessable ("Main account"), so an unkeyed digest falls
to a dictionary in seconds.

Consequence to accept: **duplicate-alias detection stops working if the key
cannot be decrypted.** That is correct behaviour — better to refuse a save
than to write a row that silently breaks the index.

## Failure must not mean loss

This is the part that matters, and the part this project has got wrong before
in other guises.

`Unprotect` fails when the database is opened by a different Windows user, or
on a different machine after a restore. When it does:

- **The row is still returned.** It is never skipped, never deleted, never
  "repaired". A record that cannot be decrypted is still the user's record.
- The undecryptable fields come back as `null`, and the record is flagged
  `Unreadable`. The interface shows the account by its Steam account name with
  a clear line saying the private details belong to a different Windows user.
- **SAV must not re-save that record.** Writing it back would replace the
  ciphertext with a null and destroy the only copy. Any save path touching an
  `Unreadable` record must refuse and say why.
- `Alias` is `NOT NULL` and `Validated()` requires it, so the fallback alias
  is the Steam account name, or the record id when there is none.

## Backup, recovery and upgrade

- **Backups** use SQLite's backup API, copying bytes. Ciphertext copies as
  ciphertext. No change, and the `-wal` handling is untouched.
- **`CheckHealth`** runs `PRAGMA integrity_check` and `Count()`. Neither reads
  a protected column, so the recovery engine's view of "is this file sound"
  is unchanged. **This is why the recovery grid stays meaningful** — the grid
  asserts about files and messages, not about field contents.
- **Restoring a backup on the same machine and user** decrypts normally.
  Restoring elsewhere lands in the `Unreadable` path above, which is a
  readable database with hidden fields, not a failed restore.
- **Upgrade** from a v0.9.0 database: `schema_version` is 1 today. Version 2
  means "protected columns". On opening a version-1 file, SAV re-writes each
  row encrypted inside one transaction, bumps the version, and leaves a `.bak`
  first. If DPAPI is unavailable the upgrade does not run and the database
  stays at version 1, readable — an unencrypted database is a worse outcome
  than an encrypted one, but a destroyed database is worse than both.
- **Downgrade** is not supported and must be stated: a v1.0.0 database opened
  by v0.9.0 shows base64 where the alias should be. The installer's upgrade
  path is one-way, which is normal, but the release notes must say it.

## What this does not do

- It does not encrypt the whole file. SQLite cannot read an encrypted file
  without SQLCipher, which is a different dependency and would break
  `integrity_check`, the backup API and the entire recovery engine.
- It does not protect against malware running as the user.
- It does not touch Steam's files, tokens, `ssfn*` or process memory. Nothing
  here reads a Steam secret; the only inputs are strings the user typed into
  SAV.

## Tests this needs before it ships

1. A note round-trips through protect and unprotect.
2. The stored bytes do **not** contain the plaintext. (Without this the whole
   feature can be a no-op and every other test still passes.)
3. Two accounts still cannot share an alias.
4. A record whose fields cannot be decrypted is still returned, with its id
   and Steam account name intact.
5. Saving an undecryptable record is refused rather than destroying it.
6. A version-1 database upgrades, and every alias, group and note survives.
7. An upgrade that fails part way leaves the database readable.
8. `CheckHealth` still reports ok.
9. A backup taken after the upgrade restores with its fields intact.
10. The recovery grid, unchanged, still passes 1,152 rows.

---

## Four holes in the above, and what closes them

Written after a review of the design itself, before any code.

### 1. The HMAC key has to live inside the database

The first draft said "stored DPAPI-protected" without saying where. It has to
be a row in the database file itself, not a separate file beside it.

Backups are taken with SQLite's backup API, which copies the database and
nothing else. A key in its own file would not be copied, so every restored
backup would arrive with alias keys it could not reproduce — duplicate
detection silently broken on exactly the path that is supposed to rescue the
user. One table, `secrets(name TEXT PRIMARY KEY, value BLOB)`, holding the
DPAPI-protected key.

### 2. "Refused forever" is not an acceptable failure mode

The draft said a save is refused when the key cannot be decrypted. That is
right for one save and wrong as a permanent state: restore a backup under a
different Windows user and the database becomes read-only for good, with no
way back short of deleting it.

So there is a re-key path. When the key cannot be decrypted, SAV says the
private details belong to a different Windows user and offers one action:
**start again on this machine.** That re-keys with a fresh random key, leaves
every undecryptable field null, keeps every row, its id, its Steam account
name and its favourite and archived flags, and takes a backup first. It is
offered, never automatic — doing it silently would destroy the aliases of
someone who had simply opened the wrong profile by mistake.

### 3. The upgrade uses the existing backup rotation

The draft invented a `.bak` of its own. There already is a rotation, and the
recovery engine and the 1,152-row grid both model it. A second backup file
with its own name is a state neither of them knows about, which is how the
`.kept-` and `.owed` gaps got into the grid's "not covered" list in the first
place. The upgrade calls the existing backup path and then runs in one
transaction.

**The re-key is the exception, and this section used to deny it.** "Start
again on this machine" writes `accounts.before-rekey-<timestamp>.db`, which
is outside the rotation on purpose: the rotation keeps three copies and ages
the rest out, and this is the only copy of the original user's encrypted
names and notes. Aging it out would destroy exactly what the backup is for.
The consequences are accepted deliberately:

- Nothing ever deletes it. Repeated re-keys leave one file each.
- The recovery engine does not know about it, so it is never offered as a
  restore source. Restoring it is a manual copy by the user.
- Because of both, **the path is shown to the user** when the re-key
  finishes. A backup nobody is told about and nothing cleans up is just a
  leak of the data it was meant to preserve.

### 4. `ProtectedData` needs a platform declaration, not a suppression

`System.Security.Cryptography.ProtectedData` is Windows-only, so CA1416 fires
in `SAV.Infrastructure`, and `TreatWarningsAsErrors` makes that a build error.
The fix is `<SupportedOSPlatform>windows</SupportedOSPlatform>` on the project
— declaring the truth — not `<NoWarn>CA1416</NoWarn>`, which hides it. The
project already targets `net10.0-windows`. Run
`dotnet list package --vulnerable --include-transitive` afterwards, as the
dependency rule requires.

## Ordering

This goes in **after** the real-Steam round, not before. The user's own list puts
the Steam items first; DPAPI touches nothing in the switching path, so it
cannot affect those results; and item 10 is an independent security review of
all new changes, which would otherwise have to run twice.

---

## Where this design was wrong

Written after the fact, because the correction cost more than the design did.

**1. It assumed one boolean could describe protection.** It cannot. Four
states are distinguishable and three of them need different words:

| State | What the user must be told |
|---|---|
| `Protected` | Encrypted here, readable here |
| `ProtectedButOldTextMayRemain` | Encrypted, but the file still holds older copies |
| `KeyBelongsToAnotherUser` | **Encrypted, and intact** — just not readable by this Windows account |
| `Unavailable` | Genuinely plain text, because Windows protection does not work here |

The first version of the footer read one bool and so was wrong in two
directions at once: it said "stored as plain text" about a database whose text
was encrypted, and "encrypted" about a file that still had the plaintext in
it. This is the "one value answering two questions" trap, and the status
filter had already paid for it once.

**2. It did not consider that the key and the data fail separately.** A
database whose key was minted here but whose rows came from elsewhere has a
perfectly usable key and not one readable field. The first implementation
reported that as `Protected` and drew a green footer over a list in which
every row had fallen back to its Steam account name. **This was found by
rendering the state, not by reading the code.**

**3. It said nothing about the plaintext already in the file.** Encrypting a
column does not remove what was there: SQLite frees the old page rather than
overwriting it. A real migrated database was searched byte by byte and still
held every group name and every note in the clear, beside the ciphertext that
had replaced them — under a footer that had just started claiming encryption.
That is worse than not encrypting at all.

**4. It implied `secure_delete` protects renames. It does not.** A probe over
raw SQLite found the old text absent after an update at the same length, and
after one that grew the cell past 4 KB, with the pragma on and off alike.
Updates rewrite the cell. Deletes are the hazard, and that is what the pragma
is pinned against.

### 5. Two HIGH defects and seven more, found by review after it shipped

The design above was implemented, tested and committed before an independent
review read it. What it found is recorded here because every one of these
passed the test suite:

1. **A failed migration claimed protection.** `MetadataProtection.None()`
   never set `State`, so it kept the enum's default — which was `Protected`.
   The footer said "High protection" over a database that was entirely plain
   text, and new records went on being written in the clear.
2. **A protected database with an unopenable key accepted plaintext.** The
   fallback that is correct for a never-encrypted file was applied to an
   encrypted one, so starring or editing wrote the alias, group, notes and
   the uppercased `alias_key` in the clear beside the ciphertext.
3. **A failed re-key left the key in memory ahead of the key on disk.** The
   field was assigned inside the transaction; a rollback does not undo a
   field.
4. **The marker could be typed.** An alias beginning `dpapi1:` was stored in
   the clear and read back as ciphertext, permanently bricking the record.
5. **Two tests certified properties they could not see.** The interruption
   test threw before any UPDATE had run; the index had no test that its HMAC
   was keyed, or that the key was random.
6. **A cold restore was broken** by trusting only nuget.org's current
   repository certificate.
7. **A failed scrub was forgotten at the next launch**, and the state it set
   was rendered by nothing.
8. **"Locked to another Windows account" asserted a cause the code cannot
   know**, and offered a re-key that could not run when DPAPI was broken
   outright.
9. **The re-key backup was outside the rotation, undocumented and
   unannounced** — see section 3 above, which used to deny it existed.

A **tenth** was found afterwards, by migrating a realistic database rather
than by reading code:

10. **The upgrade skipped any row whose alias began with the marker**, on
    the theory that it was already ciphertext. A version-1 database holds no
    ciphertext by definition, so those rows were the user's own words: they
    stayed in plain text inside a file stamped version 2 -- where the upgrade
    could never return for them -- and every read afterwards tried to decrypt
    the user's text and reported the record unreadable and uneditable. No
    unit test saw this; the 16-record migration trial did, immediately.

And an **eleventh**, from the same session's review of the fixes themselves:

11. **The footer said "stored as plain text" over an encrypted database.**
    Fixing the "naming a cause it cannot know" defect routed a version-2 file
    whose key will not open into the `Unavailable` state, whose text tells
    the user their names and notes are plaintext. They are ciphertext. That
    is the wrong-direction claim this enum was created to prevent, now with
    a sixth state, `EncryptedButProtectionBrokenHere`, of its own.

A **second independent review**, run against `84a44f7..HEAD` after the eleven
were fixed, found seven more. They are listed here because five of them were
defects in the *fixes themselves*, which is the point of reviewing a fix rather
than only writing it:

12. **The re-key's confirmation, its result and its backup path were invisible.**
    `StartAgainOnThisMachine` speaks only through `StorageMessage`: first press
    "press again to go ahead", second press the result naming the backup,
    failure the warning. That property was bound in `AllAccountsView.xaml` and
    nowhere else, the button lives in `SettingsView.xaml`, and the command never
    changes `Page`. So on the page with the button nothing appeared at all, and
    a safeguard documented as "deliberately two presses, never automatic"
    degenerated into **double-click and your names, groups and notes are
    replaced**. `MarkupBindingTests` had the same blind spot: it only asked
    about two of the four view files.

13. **A damaged index key destroyed metadata that decrypted perfectly.**
    `Unprotect` returned "unreadable" for every field the moment the alias
    index key would not open — *before attempting the decryption*. That key
    feeds the `alias_key` HMAC and nothing else; field values are protected
    with DPAPI directly. So a single damaged `secrets` blob, or one transient
    DPAPI failure on it, made the interface say "your names and notes cannot be
    read by this Windows account" (false) and offer the re-key — which then
    replaced readable values with placeholders. The `before-rekey` backup
    carried the same damaged key, so restoring it reproduced the state. This is
    finding 2 ("the key and the data fail separately") in the direction the
    first pass did not cover: *key broken, data fine* was reported as the data
    being broken.

14. **The re-key decided what to destroy by reading a marker, not by trying.**
    `Locked` was `IsProtected(alias)`. Rows are now judged by an actual
    decryption attempt, and group and notes are judged separately from the
    alias, so a readable note is not lost because the alias beside it was not.

15. **The footer's `ProtectionProblem` tooltip had no producer.** The binding
    existed and `MarkupBindingTests` proved it existed. The store set its own
    `ProtectionProblem` in six places and the view model copied it in none, so
    the property was null for the whole life of the feature — and a null
    `ToolTip` in WPF is no tooltip. A greppable markup test cannot see that the
    property it checks is never assigned; row 9 of the table below said this
    was held, and it was not.

16. **`RefreshProtectionState`'s catch arm claimed "plain text".** Any failure
    reading the state mapped onto `Unavailable`, whose detail line says the
    names and notes are stored in the clear. Asking the store is what failed,
    so what is on disk is precisely what is not known — and over a migrated
    file it is ciphertext. It now says it could not check.

17. **`Delete` bypassed the newer-version guard.** A database this build
    refuses to *edit* could still have whole records removed from it.
    `RecordSwitch` and `TrimHistory` also bypass it; they are documented in
    `KNOWN_LIMITATIONS.md` rather than guarded, because neither destroys a
    record.

18. **Fix 1's scenario test did not reach its scenario.** It is honest about
    this now rather than listed as held — see the table.

All eighteen are fixed. How each one is held is **not** uniform, and saying
otherwise would repeat the kind of claim this document already has a section
for:

| Fix | How it is held |
|---|---|
| 1 failed migration claiming protection | The fix has two halves. `None()` setting `State` explicitly is **revert-checked red**. The guard in `AccountStore.ProtectionState` that refuses to report `Protected` for an unusable protection is an **unreached backstop**: all four construction paths now set `State` explicitly, so nothing produces the state it catches, and reverting it leaves the suite green. Said here rather than listed as tested |
| 2 plaintext into a protected database | Test, revert-checked red (unit and desktop) |
| 3 key diverging on a failed re-key | Test, revert-checked red - and the check itself went hollow once when a later change shifted the injected-failure index, so that index is commented as load-bearing |
| 4 user text starting with the marker | Test, revert-checked red; the re-key's copy of the same bug has its own check |
| 5 the two hollow tests | Both now revert-checked red under the mutations that used to pass |
| 6 cold restore | **Not a test.** Proven by `dotnet restore --packages <empty dir>`: 0 NU3034, 11 projects. Nothing in the suite would catch a regression |
| 7 forgotten scrub failure | Test, revert-checked red on both halves - recording it, and reading it at startup |
| 8 naming a cause it cannot know | Test, revert-checked red |
| 9 the unannounced backup | The message is tested and revert-checked red, on BOTH paths: success names the backup, and failure now names it too — the copy is taken before the transaction, so "nothing was changed" was true of the database and false of the folder. The tooltip is pinned twice over: `MarkupBindingTests` for the binding, `The_footer_tooltip_actually_carries_the_reason` for the producer the binding test could not see |
| 1 the default-safe enum (revisited) | **Honestly unreached by its own scenario test.** `None()`'s explicit `State` is pinned by exactly one test, `The_unmigrated_protector_states_that_it_protects_nothing`, which restates the line. `A_migration_that_failed_never_reports_protection` — named and commented for the scenario — passes through the *unmigrated* guard instead and stays green when the line is reverted, at `FailProtectAfter` of either 0 or 1. The fixture is at 1 because that at least mints a key and then fails the migration; the scenario itself is still not reproduced. Said here rather than counted as coverage |
| 12 the invisible confirmation | `MarkupBindingTests` now covers `SettingsView.xaml`; removing either binding goes red |
| 13 and 14 the destroyed readable data | Two tests, both revert-checked red: one that a damaged index key leaves the details readable, one that the re-key replaces nothing it could have read |
| 15 the tooltip with no producer | Revert-checked red by deleting the one assignment |
| 16 the lying catch arm | Revert-checked red by mapping it back to `Unavailable` |
| 17 `Delete` on a newer file | Revert-checked red by removing the guard |

## 6. The gap an old build walked through, and what now closes it

Added 2026-12-16, after it happened to a real user's database rather than in
review.

**What the version guard does and does not protect.** `WrittenByANewerVersion`
stops *new* code from opening a file from the future. Nothing stops *old* code
from opening a file from the present. A build from before this design existed
opens a version-2 database, does not know the metadata is encrypted, and
writes a record the only way it knows how: plaintext alias, and an
`alias_key` that is the alias uppercased rather than an HMAC. The footer
carries on saying the names and notes are encrypted, because every other row
genuinely is.

So the file ends up mixed, and the one state SAV had no way to describe was
exactly the one it was in.

**What closes it.** `AccountStore.RepairUnprotectedRows` runs on open, for
files at the current version only. It reads `alias`, `group_name` and `notes`
raw and tests each with `MetadataProtection.IsProtected` -- deliberately not
`alias LIKE 'dpapi1:%'`, because SQLite's `LIKE` ignores ASCII case and would
mistake a plaintext `DPAPI1:...` alias for ciphertext, and because a second
copy of that predicate is how the poll and the verifier drifted apart.
Anything unprotected is re-saved through the same protection the rest of the
file uses, with `FromPlaintext` first so an escaped value is not encrypted
with its escape baked in.

**One row at a time, each in its own transaction.** The old build checked
uniqueness against plaintext keys, so it can store a name an encrypted row
already owns; recomputing that row's HMAC then collides on
`ux_accounts_alias_key`. In a single transaction one collision would discard
every other repair. A row that cannot be repaired is counted and left exactly
as it was -- never dropped, never emptied, and never a reason to fail the
open. A readable alias in the clear is a smaller harm than a deleted record.

**And the footer stops lying.** While any row is still in the clear,
`ProtectionState` returns `SomeRecordsStillPlainText`, which has its own
English and Arabic strings rather than a neighbour's. Pointing a new state at
borrowed strings is a mistake this design has already made once, which is why
the test asserts the rendered badge and detail text, in both languages, and
not the enum.

**What is still not covered, stated rather than left to be found.** A
plaintext alias that happens to begin with `dpapi1:` is indistinguishable from
real ciphertext and is left alone, reading as unreadable. Only a build older
than the `plain1:` escape can produce one, and that is the same build this
repair exists to clean up after. Backups taken between the bad write and the
repair still contain the plaintext; the repair does not reach into the
rotation, and the footer's claim is about the live file.

**Revert-checked, seven guards, all red on the final tree:** the repair call
(R48), the state gate (R49), the case-sensitive marker test (R50), the
per-row isolation (R51), the post-repair scrub (R52), continuing past a row
that cannot be repaired (R53), and the recount after a save (R54).

R52 took three attempts to measure honestly and the first two disagreed with
each other, so the method is worth stating. It first read GREEN, from a tree
a crashed script had silently left a foreign mutation in. It then read RED,
from the same contaminated tree. Both were artifacts. What finally settled it
was the FIXTURE: every byte scan here ran after closing the store, and
closing the last connection to a WAL database checkpoints and deletes the log
by itself -- so no scan could distinguish a repair that removed the old
frames from a close that did. With a second connection held open throughout,
which is what the real incident looked like, R52 is RED. `secure_delete`
zeroes space freed inside a new page image; it never rewrites a frame already
in the log. Only the truncating checkpoint does, and 103 KB of real plaintext
sat in exactly such a log for hours.

The migration's own scrub test was the same artifact, since it also scans a
closed file. That was recorded here and not chased, and it was hiding a real
defect: an independent review of 1.0.3 found that the main file kept the old
text until SAV closed. `ScrubCompletionTests` now scans the database, its log
and its index while the store is open and a second connection holds the log.

**Not revert-checked, and said so:** the five-second `CommandTimeout` on the
repair's read and writes. No test holds the write lock while the repair runs,
so nothing here would go red if the cap were removed. It is there because the
default is thirty seconds per statement, on the UI thread at startup, and
three SAV instances at once is an observed state rather than a hypothetical.
