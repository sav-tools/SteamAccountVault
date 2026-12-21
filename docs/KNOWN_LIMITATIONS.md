# Known Limitations

Version 1.0.0, 2026-12-18 (first written for 0.9.0, 2026-12-06). Read this before relying on SAV.

## Why this is not called 1.0

The brief's acceptance criteria are partly met. Being specific:

| Criterion | State |
|---|---|
| Previous failure investigated | **Met** — `ROOT_CAUSE_ANALYSIS.md` |
| Safe switching mechanism demonstrated | **Met** — 19 real switches, verified |
| Active account verifiable | **Met** — via `ActiveProcess\ActiveUser` |
| No artificial account limit | **Met** — 10,000 records measured |
| Real and simulated results separated | **Met** — separate documents, never totalled |
| Arabic and English interfaces | **Met** — live switching, RTL verified |
| Interface matches the approved design | **Mostly** — card view done; list and compact table views are not |
| Recovery mechanisms tested | **Met** — 15 tests inducing real failures on real files, including locked files and symbolic links |
| Security review completed | **Partly** — design and dependency scan done; no independent audit |
| No authentication secrets exposed | **Met** — nothing in the codebase can read them |
| Installer and portable builds work | **Met** — both built; install → run → uninstall verified, leaving zero files |
| Limitations documented | This file |

Calling it 1.0.0 would misrepresent the remaining gaps: the security review is
a self-audit, nothing is code-signed, and all real-world evidence comes from one
machine.

## Steam behaviour SAV cannot change

- **A remembered account is not a guaranteed session.** Steam can reject and
  clear a token with no warning; it happened twice on the test machine. SAV
  therefore never shows "Ready" — only Remembered, and only *verified* after a
  switch actually succeeds.
- **Offline-mode accounts cannot be verified.** Accounts with
  `WantsOfflineMode=1` never sign in to a Steam server and so never populate the
  active-user signal. Three of the six accounts on the test machine are like
  this. Switching to them reports *switched, not signed in* — honest, but not a
  confirmation.
- **Session retention is Valve's to decide.** No maximum is documented, and none
  was found (Steam's cache held 7 records against 6 listed accounts). That is an
  observation on one machine, not a guarantee.
- **The mechanism is observed, not contracted.** Everything SAV relies on was
  measured against Steam client build **1794536281**. Valve can change it in any
  update. SAV detects the build, fails closed on an unfamiliar file format, and
  reports "unverified" rather than guessing.

## Not tested

- **Recovery of a damaged *Steam* file.** SAV's own files are covered by real
  induced-failure tests; Steam's are not, though SAV does not write them on the
  default path.
- **Retention across a Windows restart.**
- **More than 6 accounts as real Steam sessions.** The brief asked for real
  switching at 2, 5, 6, 8, 10 and 20 accounts. The test machine has **6**
  remembered sessions, so 8, 10 and 20 cannot be exercised as sessions at all.
  The user's decision, recorded on 2026-12-08, was to scope the real-Steam
  acceptance tests to those 6 rather than create more Steam accounts.

  So the distinction the brief itself draws matters here, and this document
  will not blur it:

  | | verified against real Steam | verified as SAV records only |
  |---|---|---|
  | **2, 5, 6 accounts** | yes | yes |
  | **8, 10, 20 accounts** | **no — not possible on this machine** | yes |
  | **10,000 accounts** | no | yes, with timings |

  There is **no account limit in SAV**, and the record side is measured to
  10,000. But "SAV handles 20 accounts" is a claim about records, not about 20
  Steam sessions switching correctly, and nobody has observed the latter.
- **Switching while Steam is mid-update.**
- **Windows 10.** Built and tested on Windows 11 (10.0.26300) only.
- **Any machine but one.** All real-Steam evidence comes from a single PC, one
  Steam build, one network.

## Not built

> **This list was out of date and is corrected here.** It carried list and
> compact table views, the light theme and the Windows Hello lock as "not
> built" after all three had been implemented for the v1.0.0 work. A
> limitations document that undersells the product is still a limitations
> document that is wrong, and it is the one file a reader is most entitled to
> take literally.

- Account avatars from Steam, import/export of account metadata, keyboard
  shortcuts, startup-with-Windows, update checks.
- **Restoring a set-aside backup from inside the app.** When you decline an
  offered restore, SAV copies your backup to `accounts.db.bak.kept-<stamp>` and
  tells you where it is. Putting it back is a manual step: close SAV, rename
  that file to `accounts.db`, start SAV again. There is no button for it.
- **Arabic for the recovery engine's own messages.** The startup recovery
  dialogs are translated, but the engine's `Explanation` text is English only,
  and it is shown verbatim in more places than this list used to admit: the
  locked, unsafe and corrupt-database cases, the restore-offer dialog when your
  database is missing but a backup is there, and the outcome dialog after
  **every** restore — including a successful one and including the sentences
  about files SAV could not put back. So an Arabic user who ever needs recovery
  sees an English sentence at the moment it matters most. The dialog's own
  heading, buttons and the "your copy is here" labels around it are translated.

### Built since this list last said otherwise

- **List and compact table views.** All three view modes are wired
  (`--list`, `--table`).
- **Light theme.** `ThemeManager` applies it live via `DynamicResource`
  (`--light`).
- **You cannot yet name, group or annotate an account.** `AccountRecord`
  carries `Alias`, `Group`, `Notes` and `Archived`; the account list shows a
  **Group** column and a **Group** filter above it. Nothing in the interface
  can set any of them — the only record SAV writes is the favourite star. So
  the Group column reads `—` on every row and the filter offers only "All
  Groups", for everyone, always. It is a control that cannot yet do anything.
  This is the widest gap between what SAV stores and what it lets you manage,
  and it is a missing feature rather than a fault: nothing misbehaves, the
  fields simply have no way in.

- **A record is invisible while Steam has forgotten its account.** The list is
  built from the sessions Steam remembers, so if Steam drops one — a token
  rejected or revoked, which its own logs show happening without warning —
  your favourite for that account stops being shown. **It is not deleted.** It
  stays in `accounts.db`, archived records included, and comes back as soon as
  you sign into that account in Steam again; this is pinned by
  `A_record_survives_Steam_forgetting_the_account_it_belongs_to`. But while it
  is gone from the list, nothing in the interface tells you the record is
  still there.

- **How many accounts SAV can show is Steam's number, not SAV's.** SAV stores
  as many records as you like — the store reads 10,000 of them in about 25 ms
  on this machine, and the `loginusers.vdf` parser is tested at 10,000
  accounts. But the account list is built from the accounts **Steam itself
  remembers**, and your records attach labels, groups and favourites to those.
  This follows from the one rule SAV will not bend: it has no password field
  anywhere, so it cannot create a session, only recognise one the official
  Steam client already made. An account Steam has forgotten disappears from
  the list until you sign into it in Steam again. Treat "unlimited records" as
  a statement about storage, never as a count of accounts you can switch to.

- **Windows Hello lock.** `SAV.Security/WindowsHello.cs`, optional. Note what
  it is: the lock hides the window and requires Hello to reveal it. It is
  **not encryption** and the database is unaffected, because SAV holds no
  credentials for it to protect.

  Your choice of lock is remembered in `settings.json`, beside the database
  in SAV's data folder. Both are ordinary files owned by your Windows
  account, so anything already running as you can read the account list or
  switch the lock off. The lock keeps someone who walks up to an unlocked
  screen out of the window; it is not a defence against software running as
  you, and it was never built to be one. If the lock is on but Hello has
  since been removed from the machine, SAV says so and lets you in rather
  than shutting you out of your own records.

## What the backup of your account list does and does not promise

SAV keeps its own two-generation backup of your labels, groups and notes beside
the database: `accounts.db.bak` and, behind it, `accounts.db.bak.1`. Three
things about it are worth knowing before you rely on it.

- **The previous generation ages out, by design.** Every healthy start refreshes
  `.bak` and moves the old `.bak` to `.bak.1`. So two starts after you delete a
  record by mistake, no SAV backup has it any more. `.bak.1` buys you one
  restart, not a history. If you want a history, copy the folder yourself.
  SAV does protect this generation whenever it finds the database damaged or
  missing — it is only ordinary running that ages it out.
- **No backups are taken while SAV's data folder is reached through a link.**
  If the folder, or any folder above it, is a junction, symbolic link or mount
  point, SAV refuses to write backups: it cannot tell where the copies would
  really go, and writing through a link it has not verified is how a planted
  link redirects a restore. SAV still starts and still works; it says so once
  at startup. Move the folder somewhere ordinary to get backups back.
- **Copies SAV sets aside are never deleted for you.** When SAV finds something
  it cannot make sense of, it puts a copy of what it found under a name ending
  `.kept-` followed by a date and never writes to it again. Identical copies are
  not made twice, but nothing removes them: they are copies of your data, and
  deleting them is your call. If the folder grows, they are what to delete.
- **SAV can pause its own backups, and will say so when it does.** If a backup
  file is in the way of the rotation and SAV cannot move it — usually because a
  file-sync or antivirus tool has it open — SAV stops refreshing backups rather
  than overwrite it, leaves a note called `accounts.db.owed` beside the
  database, and retries every time it starts. SAV keeps working normally
  meanwhile; it just is not taking new backups — **accounts you add while it is
  paused have no backup at all**, so it is worth sorting out rather than
  leaving. The note holds no account data and names the file. Closing whatever
  has the file open resumes backups.
  Failing that, **copy the named file somewhere safe first and then delete that
  file** — the note goes with it. Do not delete the note on its own and leave
  the file: the note is the only thing holding the rotation back, so removing
  it hands the file straight to the next overwrite. (This paragraph said the
  opposite until an audit found the same contradiction in two other places;
  three different SAV messages gave three different answers, and this one gave
  the worst of them.)
- **The note itself can get stuck, and that pauses backups too.** If SAV
  cannot delete its own `accounts.db.owed` — the file is marked read-only, or a file-sync or
  antivirus tool has it open — SAV cannot prove the obligation is discharged,
  so it keeps backups paused and names the note. Deleting that file resumes
  them, and on this path that is the right thing to do: the note is all that
  is left to clear. Your accounts are not at risk, but while it is stuck
  **accounts you add are still not being backed up**.
  (Until a fourth audit, SAV instead carried on refreshing, which recreated the
  file the note was about, so the whole pass repeated on every launch — a
  message box and a full copy of the database each time, forever.)
- **SAV can refuse to start when it cannot show you a message.** Recovery
  sometimes has to tell you something before the account database is opened —
  a question about restoring a backup, or a warning that copies of your records
  must be moved by hand. If Windows cannot display that message at all, SAV
  does not start, because carrying on would mean acting on a decision you were
  never shown, and on one path would create an empty database over a missing
  one. It writes what happened to `errors.log` in SAV's data folder first, so
  there is a record even when nothing can be displayed. Restarting Windows
  usually clears it. (Until a fifth audit, one of these paths exited in total
  silence — no dialog, no log line, nothing. A seventh then found the fix
  for a duplicate dialog had brought the silence back on most of those
  paths; both the dialog and the log line are now checked on every
  refusing row of the recovery grid.)

## Reading Steam's `config.vdf` for account names

SAV reads one block out of Steam's `config.vdf` — `Accounts`, which maps account
names to SteamIDs — purely to label accounts whose name Steam did not record in
`loginusers.vdf`. It is a fallback: when it yields nothing, those accounts show
without a friendly name and nothing else changes.

That read deliberately stops at the end of the `Accounts` block and never looks
further, because what sits a few hundred bytes past it in a real `config.vdf` is
the `depots` block, which holds depot decryption keys. Reading those would
breach the brief's prohibition on touching authentication material, and three
rounds of this project have found three different ways a line-by-line reader can
run past a block's end.

Two limits of that reader are worth stating rather than discovering:

- **A duplicate `Accounts` key is read first-wins; a full parse would be
  last-wins.** A streaming reader stops at the first block with the name it was
  asked for, because carrying on to find out whether a second one exists means
  reading the whole file — the one thing it exists not to do. Steam does not
  write duplicate keys, so this is a difference in principle rather than one
  anybody will meet.
- **SAV's reader is stricter than a full parse, and fails closed.** If anything
  at all sits between the `Accounts` key and its opening brace, or the block
  nests deeper than the account-list shape allows, SAV returns nothing rather
  than guess. A full parse would accept some of those files. The cost is the
  fallback name map; the alternative is a reader that keeps going when the file
  is not the shape it believes, which is how it would reach the depot keys.

## Security caveats

- **Nothing is code-signed.** SmartScreen will warn. Verify `SHA256SUMS.txt`.
- **The local database is only partly encrypted.** The names, groups and notes
  you type are encrypted with Windows DPAPI for your Windows account (see
  "Encrypted metadata" below). Steam's own account names and IDs, colours,
  favourites, archived flags and switch history are not -- Steam keeps the
  names and IDs unencrypted in `loginusers.vdf` a directory away. DPAPI stops a
  copied file being read under another account; it does not stop anything
  running as you, which can decrypt exactly as SAV does.
- **No independent security audit.** The design was reviewed against the brief's
  prohibitions and the dependency scan is clean, but one author reviewed it.
- A real high-severity CVE was found and fixed during development
  (GHSA-2m69-gcr7-jv3q, a vulnerable transitive SQLite). Re-run
  `dotnet list package --vulnerable --include-transitive` after any change.

## Honest summary

The thing the product exists for — switching Steam accounts safely, and knowing
whether it worked — is built and demonstrably works, for online and offline
accounts, across a restart and a full power-off. The evidence base is still one
machine and one person's accounts, nothing is code-signed, and every limit on
this page is real. `docs/REAL_TEST_RESULTS.md` records what was measured and
what was not.

## What your aliases, groups and notes are, and are not

You can now give an account your own name, put it in a group, pick a colour
for it and write notes against it. All of that is **yours**, not Steam's: SAV
stores it and Steam never sees it.

It is stored in `accounts.db`, in your own user profile folder. The name you
gave an account, its group and your notes are encrypted with Windows DPAPI for
your Windows account; the colour, favourite and archived flags are not. Read
"Encrypted metadata" below before copying the file anywhere.

Nothing you type here is sent anywhere. Encryption with DPAPI protects the file
from being read under a different Windows account or on another computer. It
does not protect it from programs running as you, which can decrypt it exactly
as SAV does, or from an administrator who takes over your account.

**Do not put a password or a Steam Guard code in the notes.** SAV never asks
for either and has no use for them. The notes box is for your own reminders.

What this does mean in practice:

- Notes and aliases never appear in the diagnostic report. The report has no
  field that could carry them.
- The redaction applied to `errors.log` covers Steam identifiers and account
  names. It does not scan for free text you typed, because it has no way to
  know it. Nothing writes your notes to the log today.
- Aliases may be real names if you choose real names. Keep that in mind before
  sending anyone a diagnostic export, although the export does not include
  them.

## An account Steam has forgotten is shown, not hidden

Earlier versions built the account list from the sessions Steam currently
remembers. If Steam dropped one — a token rejected or revoked, which happens
without warning — the account vanished from SAV along with everything you had
set on it.

It no longer does. The record stays in the list with the status **Previously
Remembered**, keeping your name for it, its group, colour, notes and
favourite. SAV cannot switch to it, because there is no session to switch to,
so the card offers to open Steam instead. Sign in there once and the account
comes back to normal with everything you set still attached.

## Archived accounts are hidden, not deleted

Archiving files an account away: it leaves the list, and **Show archived**
brings it back. It is never removed from the database, and a search still
finds it even when archived accounts are hidden — so typing a name can never
make SAV look like it lost the account.

There is no delete. Nothing in SAV removes an account record.

## Encrypted metadata: what you lose by moving the database

Added 2026-12-12, when DPAPI protection went in. Read this before copying
`accounts.db` anywhere.

SAV encrypts the three things you typed yourself — **the name you gave each
account, its group, and your notes** — with Windows DPAPI at CurrentUser
scope. The encryption is tied to your Windows account on this computer.

### What that means in practice

| You do this | What happens |
|---|---|
| Use SAV normally | Everything decrypts. You never notice it. |
| Restore a backup, same Windows account, same computer | Everything decrypts. |
| Copy the database to **another Windows account** on this computer | Your accounts are all still listed, with their Steam names, their favourites and their archived state. **Your own names, groups and notes cannot be read.** |
| Copy it to **another computer** | The same. |
| Sign back in as the original Windows user | Everything decrypts again. Nothing was lost. |

### When it cannot be read

SAV shows the account under its **Steam** account name, says the private
details **cannot be decrypted by this Windows account**, and **refuses to
save changes.** That refusal is deliberate. The record on disk still holds
your real name for the account, encrypted; the name on screen is a placeholder
so there is something to show. Saving would write the placeholder over the
only copy you have.

The wording is careful on purpose, and an earlier version of this page was
not. SAV cannot tell *why* a value will not decrypt: another Windows account,
another computer and a damaged file all arrive at the same failure. Naming
one of them would send you looking for an account that had nothing to do with
it, so the app says what is true of all three.

Where the whole database's key will not open, SAV also refuses to save
**new** details — not just edits to the locked records. Writing them in plain
text into a file whose other rows are encrypted, under a banner that says
they are encrypted, is worse than either state on its own.

If the database really has moved for good, **Start again on this machine**
(in Settings, shown only when this situation actually applies, and never when
Windows protection is broken outright — there the button could only fail)
re-keys it: every account is kept with its Steam identity, favourites and
archived state, readable names and notes are carried over and re-encrypted,
and only the unreadable ones are replaced. **A backup is taken first**, at a
path SAV shows you when it finishes. That file is **not** part of the normal
`.bak` rotation and nothing will ever delete it, so move or remove it
yourself once you are sure you no longer need it. It is never done
automatically.

### The backups beside the database stay in plain text for one more launch

**Measured, not reasoned.** A database is migrated when SAV opens it; the
backup is refreshed afterwards, from the already-encrypted file. The copies
that were already on disk are not touched. With a version-1 install that has
`accounts.db`, `accounts.db.bak` and `accounts.db.bak.1`:

| Point in time | `accounts.db` | `.bak` | `.bak.1` |
|---|---|---|---|
| Before the upgrade | plain | plain | plain |
| After the **first** launch on the new version | encrypted | encrypted | **plain** |
| After the **second** launch | encrypted | encrypted | encrypted |

So there is a window of exactly one launch in which a complete, readable copy
of every alias, group and note sits beside an encrypted database. **If you
upgrade, open SAV once and then never open it again, that copy stays there
indefinitely** — nothing else in the application ever rewrites it.

**SAV does not delete or encrypt those files, and that is a deliberate
choice, not an oversight.** They are the recovery net: a backup SAV has
quietly destroyed is no longer a backup, and auto-migrating a backup would
break the rule that a restore gives you back exactly the bytes you inspected.
Losing records is a worse outcome than a readable copy of their names.

If the names and notes matter to you, open SAV twice after upgrading, and
then delete any `accounts.db.bak*` files you do not want.

**The first start of 1.0.3 rewrites the live database once** to clear out old
text that 1.0.2 and earlier may have left in its unused space. A backup taken
before that can still hold such text until it is rotated out, as above. If
another program holds the file at that moment, SAV says so in the footer and
tries again at the next start.

**And note what "replaced" means.** The new file is written over the old one
through the filesystem. SQLite's `secure_delete` and the post-migration
VACUUM only clean the *inside* of the database file; neither can reach bytes
the filesystem has released. On most drives the old content survives in freed
clusters until something reuses them, and on an SSD it may persist longer
still. This is a limit of file-level backups, not something SAV can fix from
inside.

### A value beginning `plain1:` in an old database loses that prefix

When Windows protection is unavailable, SAV stores metadata in the clear and
escapes any value that would otherwise be mistaken for ciphertext, by putting
`plain1:` in front of it. When such a database is later migrated, the escape
is stripped before the value is encrypted.

This is ambiguous for exactly one case: text that genuinely began with
`plain1:` and was typed into a build older than the escape. That text loses
the prefix once, on migration. The alternative — not stripping — would
permanently corrupt every value this build legitimately escaped, which is
both more likely and worse. The behaviour is chosen; it is not a bug.

Text beginning `dpapi1:` is **not** ambiguous and is preserved exactly. A
version-1 database contains no ciphertext by definition, so such a value is
always the user's own words.

### An orphaned `catalog.json` may be sitting in your SAV folder

Versions 0.3.0–0.5.1 — the earlier attempt, before SQLite — kept accounts in
`catalog.json`, in the same folder. **Nothing in the current application
reads or writes that file.** If you used one of those versions, it is still
there, and it contains the aliases, groups, favourite and archived flags you
set then, **in plain text**.

SAV does not delete it, because it is your data and it is the only copy of
whatever you entered in those versions. If you do not want it, delete
`catalog.json` yourself.

**Corrected in 1.0.1.** This section used to say those records "were never
imported into the SQLite database". That was wrong for the development
machine: its three `catalog.json` records were imported once, by hand, on
2026-12-13 -- a one-off migration, not something the application does (no
code in `src/` reads `catalog.json`, then or now). The file stores an alias,
a group and two flags against its own id and **no Steam account name or
SteamID**, so the imported records name no Steam account. 1.0.0 showed them
as "Previously Remembered", which read as Steam having evicted two sessions;
1.0.1 shows them as **Unlinked** (see below).

### "Previously Remembered" and "Unlinked" are different things (1.0.1)

Both describe a SAV record with no session Steam currently lists, so neither
can be switched to. They differ in what SAV knows about the past:

- **Previously Remembered** -- the record names a Steam account (an AccountID
  or a login name, both of which only ever come from Steam's own files), and
  Steam no longer lists that account. Steam did remember it once. Signing in
  through the official client brings it back.
- **Unlinked** -- the record names no Steam account at all. Nothing shows
  Steam ever remembered it, so nothing was lost. Use **Link...** to say which
  account it belongs to (if that account already has a record, the two are
  merged and you choose, field by field, which values to keep), or
  **Delete...** to remove it from SAV. Neither touches Steam.

Suggested matches in the link dialog are based on similar names only. They
are labels, never a selection: nothing is linked or merged until you choose
an account and confirm.

The summary tiles count these separately -- **Steam Accounts**, **Unlinked
Records** and **Previously Remembered** -- because a single total of rows
made three labels look like three accounts. Like the other tiles, they count
archived records too, so a tile can be one higher than the cards visible
while "Show archived" is off.

### Steam's limit on remembered accounts is not documented

SAV can only switch to accounts Steam itself remembers, and how many that is
is Valve's behaviour, not SAV's. No figure from Valve was found. One
third-party switcher claims Steam prunes its list to "its usual handful"; it
gives no number and no source. On the development machine Steam remembered
**nine** accounts on 2026-12-18, each with its session key present, and no
account has been seen dropping out of Steam's list in the copies Steam keeps
of it. That is an observation, not a guarantee: a client update could
change it. If Steam ever does drop an account, SAV keeps your record and
shows it as Previously Remembered rather than losing it.

### What this protection does NOT do

- **It does not protect against anything running as you.** A program running
  under your Windows account can decrypt this exactly as SAV does. DPAPI
  separates Windows accounts and machines; it is not a defence against
  software you have already run.
- **It does not encrypt Steam's data, and deliberately does not encrypt
  SAV's copy of Steam's account names or IDs.** Steam keeps those in the
  clear in `loginusers.vdf`, in a folder beside SAV's database. Encrypting
  SAV's copy would hide nothing that is not already readable a directory away,
  while making the protection sound broader than it is.
- **It is not a password.** There is nothing to type and nothing to forget.
  Anyone who can log in as you can read it.
- **It does not survive a Windows profile being recreated.** A reset profile
  gets new DPAPI keys even with the same username.

### If Windows cannot protect at all

On a machine where `ProtectedData` fails, SAV still opens and still works, and
your names and notes are stored as **plain text**. The footer says "Limited
protection" and states that in words. SAV does not refuse to start, and it
does not claim encryption it is not providing.

### Backups made before the upgrade are still plain text

The upgrade encrypts `accounts.db` and rewrites its free space. **It does not
reach back into copies that already exist**, and deliberately does not delete
them — a backup you may need is not SAV's to destroy on your behalf.

So after upgrading from 0.9.0 or earlier:

- `accounts.db.bak` and `.bak.1` rotate out on their own after a couple of
  launches, because each launch refreshes them from the (now encrypted)
  database.
- **`.kept-*` quarantine copies and any backup you made yourself do not.**
  They keep your names, groups and notes in plain text for as long as you
  keep the file.

If that matters to you, delete those copies once you are satisfied the
upgrade worked. Check the account list first: the names, groups and notes
should all be exactly as you left them.

This was measured, not assumed — a migrated database was searched byte by
byte for the text that had been in it.

## A database written by a newer version of SAV

Opening a file stamped with a schema version this build does not understand is
allowed — refusing would lock you out of your own records — but **editing is
refused**, because the upgrade step only runs below the current version, so this
build would otherwise write a future file using today's assumptions. `Delete`
is refused for the same reason.

Two writers are deliberately **not** guarded: `RecordSwitch` and `TrimHistory`,
which append to and trim the switch history and run on **every switch**. So a
newer database does get written to during ordinary use. Guarding them would make
an ordinary switch fail against a future file, which is a worse outcome than a
longer history table; neither destroys an account record. If you have opened
your database with a newer SAV and then gone back to this one, the switch
history is the one thing that may have been touched.

## If this database's key is damaged

The alias index key lives in the database's own `secrets` table, protected by
Windows. If that one value is damaged while the account rows are intact, SAV
now still reads every name, group and note — field values are protected
directly by Windows and never needed the index key. Earlier builds reported
them all as unreadable without trying, and the "Start again on this machine"
button then replaced readable values with placeholders.

What a damaged key does cost you is **duplicate-name detection**: the stored
index values no longer match the live key, so two accounts could end up sharing
a name. Removing the key row entirely has the same effect, and SAV mints a
fresh key in that case without warning.

## Switching to an account that starts in offline mode

**Offline mode is a supported, first-class state.** SAV switches to an account
that starts offline the same way it switches to any other, and never changes
the account's offline preference to make verification easier. The sections
below set out exactly how much of such a switch can be confirmed, because the
honest answer is "most of it, but not all".

### Why the usual verification cannot work

SAV normally confirms a switch by reading
`HKCU\Software\Valve\Steam\ActiveProcess\ActiveUser`, which holds the
AccountID of the signed-in account. An account with `WantsOfflineMode=1` never
signs in to a Steam connection manager, so **`ActiveUser` stays `0` for as long
as that session lasts**. Measured on a real account: the value held at `0`
across 8- and 10-second dwells while the client process was alive and healthy.
It is not a timing problem and no amount of waiting fixes it.

### What SAV uses instead

Steam writes a `Timestamp` into `config/loginusers.vdf` when it completes a
login, **including an offline one**. Two real measurements:

- **Online login.** `logs/connection_log.txt` recorded
  `Logged On ... processing complete` at 14:32:52, and that account's
  `loginusers.vdf` timestamp reads 14:32:53 -- one second **after** the logon
  completed.
- **Offline launch.** The client process started at 14:36:14 and the offline
  account's timestamp was rewritten to 14:36:17, the same second
  `logs/console_log.txt` recorded `System startup time: 2.22 seconds`. There is
  **no connection-log entry at all** in that window, confirming the session
  never reached a connection manager.

So the stamp follows session establishment, online or offline, and Steam writes
it with no network involved.

One line in that same second looks alarming and is not: `console_log.txt`
records `Store/Community web auth request failed: Auth error` at 14:36:17. That
is the store and community web view failing to authenticate because there is no
network, which is exactly what offline mode means. It is noted here so a reader
who finds it does not think it was passed over.

SAV reads that value and accepts it as verification only when all three of
these hold:

1. A Steam client is running and its start time is readable.
2. The account's timestamp is **at or after the second** that client started
   in. A leftover value from a previous session is therefore rejected rather
   than mistaken for a fresh sign-in. (Up to 1.0.2 there were five seconds of
   slack here, enough for the previous session's record to pass after a quick
   restart.) During a switch the record must also be **newer than the one that
   was there** after Steam closed; if that could not be read, or the clock was
   set back so that the new stamp is not newer, the switch is reported as
   unverified.
3. **No other account has a newer timestamp.** If a different account logged in
   more recently, SAV declines instead of guessing.
4. **The timestamp is not in the future.** Added 2026-12-14 after an
   independent review. Without this, the floor was the only bound, so a record
   dated ahead of the wall clock won "newest since the client started" in every
   session until the clock caught up -- and permanently, because Steam only
   rewrites that stamp on the account's next successful login. A future stamp
   is ordinary rather than exotic: a dual-boot Linux writing localtime to the
   RTC, a dead CMOS battery, a resumed VM snapshot, or a clock moved forward
   and back. Such a record is skipped rather than treated as fatal, so one bad
   row cannot disable the feature for an otherwise healthy install.
5. **The running process is the installed Steam client.** Also added
   2026-12-14. `GetProcessesByName("steam")` matches on name alone, so a
   second install, a hung client, or any unrelated `steam.exe` used to count
   -- and each could only drag the anchor earlier, which is the direction that
   lets stale records through. A process whose executable path cannot be
   confirmed against the install is dropped rather than trusted.

When all five hold, the outcome is `OfflineSessionVerified`. When any fails,
the verifier returns `OfflineNoSession`, which the coordinator upgrades to
`SwitchedNotSignedIn` only when Steam is running and the selection marker names
the target; otherwise it reaches the dialog as a failure reading "could not be
verified". An earlier version of this paragraph said `SwitchedNotSignedIn` was
the single outcome in every case, which was wrong in both directions.

**Why the selection marker is not used for this.** `AutoLoginUser` is what SAV
itself wrote moments earlier, so reading it back only proves SAV can read its
own write. It confirms what was *requested*, never what Steam *did*. The login
timestamp is written by Steam, which is what makes it evidence.

### What this does and does not prove

| Claim | Status |
|---|---|
| Steam recorded a login for this account during this session | **Verified** |
| The account is the most recently logged-in one on this machine | **Verified** |
| An online session exists | **No** -- by definition there is none |
| Anything needing the network works | **No** -- it does not |
| Steam's window is showing this account right now | **Not proven** -- see below |

Two residual gaps, both recorded rather than hidden.

**1. The reading is not continuous.** The timestamp proves Steam *logged the
account in*, not that the session is still live at the moment you read it. If
the user signed out in the seconds after the switch, SAV would still report the
switch as verified. Narrow -- it needs the user to act inside the verification
window -- and the same class of gap every check-then-report design has. Note
that this is true of the switch dialog and **was** false of the account card,
which re-asserted the claim every five seconds for the life of the process;
since 2026-12-14 the card applies the same gates the verifier does, so an
online account signed out to Steam's picker no longer reads Active -- Offline.

**2. A FAILED offline login has never been observed.** Every measurement above
is of a login that succeeded. If Steam stamps the timestamp on *attempt*
rather than on *success*, then an offline account whose cached session has
expired would be reported as a verified offline session when it actually
failed. The reasons to think it stamps only on success are that the field
orders Steam's own account picker by last login, so stamping failures would
corrupt that ordering, and that `LogonFailure` is recorded on a separate path
in `logs/console_log.txt`. **That is inference, not measurement**, and until a
failed offline login is observed it is the weakest link in this verification.

**3. A clock moved BACKWARDS before Steam starts.** `Process.StartTime` is
wall-clock, and there is no monotonic alternative that survives a reboot, so a
clock set back before the client launches puts the anchor behind records that
really are stale. The future-stamp bound above does not help here: these
records are in the past, just not this session's past. Recorded as a limit
rather than fixed, because no reading available to a user-mode process can
distinguish it.

This gap has a converse worth stating plainly, because it is the limit on what
the user asked for. **For an offline-flagged account, SAV cannot detect failed
authentication.** Such an account produces no `ActiveUser` value whether it
succeeded or failed, so SAV can report "Steam recorded a login" or "could not
tell" -- never "authentication failed". If an offline account stops working,
the Steam client is the place that will say why, not SAV.

### An offline launch is not an authentication failure

These are different results and SAV keeps them apart:

| Outcome | Meaning | Is anything wrong? |
|---|---|---|
| `Completed` | Signed in and active online, identity matched | No |
| `OfflineSessionVerified` | Steam signed the account in **offline**, confirmed from Steam's own login record | **No** -- offline mode is a choice |
| `SwitchedNotSignedIn` | Steam selected the account; SAV could not confirm who is active | Unknown |
| `AuthenticationRequired` | Steam is asking for credentials or a Steam Guard code | Yes -- the user must act |

`AuthenticationRequired` is reached only by an account **without** the offline
flag that fails to sign in. An offline account can never produce it, so an
offline launch is never reported as a credential problem. The interface says
"Switched ... Steam signed it in offline" and leaves Go Online as the user's
choice to make, not a step SAV asks for.

### What SAV does not do

It does not write `loginusers.vdf`, clear `WantsOfflineMode`, or alter any
account's offline preference. The file is opened read-only, and only the
`Timestamp`, `WantsOfflineMode` and account-name fields are read -- never
`ssfn` files, never token values, never process memory.

## Only one copy of SAV at a time, within one Windows session

SAV claims a named mutex, `Local\SteamAccountVault.SingleInstance`, at
startup. A second launch finds it taken, asks the running copy to show
itself and exits. Verified by launching the installed build three times:
one process.

Two limits are worth stating rather than discovering:

- The name is in the `Local\` namespace, so it is per Windows **session**.
  Two different users signed in at once on the same machine each get their
  own copy. That is intended -- their account lists are separate files under
  separate `%LOCALAPPDATA%` folders, and DPAPI would not let either read the
  other's anyway.
- An **elevated** copy running beside a normal one is not prevented. If the
  mutex cannot be opened at all, `TryClaimSingleInstance` writes a crash note
  and returns true, on the principle that a mutex problem should not stop
  someone running their own application. This has not been tested, because
  testing it means accepting a UAC prompt by hand.

The enforcement lives in `App.xaml.cs`, which has no automated coverage --
see the trap about that file in `CLAUDE.md`. It is checked by running the
application, and nothing stops a future edit breaking it silently.

## Updates (1.0.3)

- **One update source, two keys.** SAV accepts releases only from
  `sav-tools/SteamAccountVault` on GitHub, signed by one of the two keys
  built into it. If that repository is renamed or moved, copies already
  installed keep looking at the old name and must be updated by hand once.
- **1.0.2 and earlier cannot update themselves.** Install 1.0.3 by hand over
  them; the updater works from 1.0.3 on.
- **The installer is not Authenticode-signed.** Downloads are verified against
  a signed release description, but Windows SmartScreen may still warn about
  the installer, and a copy obtained outside SAV is checked only if you verify
  `SHA256SUMS.txt` or run `sav-release-signer verify` yourself.
- **A withheld update cannot be detected.** Someone controlling your network
  can stop SAV from seeing a new release (it then reports offline, an error, or
  up to date). Signing prevents a forged or older release, not a hidden one.
- **SAV remembers the newest release it has accepted, in one small file.** If
  that file is damaged, SAV starts it again and says so on the update card;
  until the next release is accepted, an older signed release that is still
  newer than your version could be offered as the newest. If the file cannot be
  read or written, SAV offers nothing.
- **Rollback covers a failed install, not a power cut.** If Windows loses power
  while the installer is copying files, the program folder may hold a mix of
  versions. Your data folder is not touched. Run either version's installer by
  hand to repair it; the next start reports the update result as unknown.
- **Portable copies are updated by hand.** SAV downloads and verifies the zip
  and shows it; extracting it is up to you.
- **One end-to-end machine.** The update flow was tested end to end on one
  Windows 11 machine, in an isolated test identity, with a local release folder
  instead of GitHub. The GitHub transport is covered by unit tests against a
  simulated server and by one measured redirect chain, not by a live release.
