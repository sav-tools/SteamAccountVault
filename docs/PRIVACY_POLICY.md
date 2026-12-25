# Privacy Policy

Version 1.0.4 · 2026-12-25 (first written for 0.9.0, 2026-12-07)

## The short version

**SAV sends nothing about you or your accounts, anywhere, ever.** Since 1.0.3
it has exactly one network capability: **checking for a new version of SAV**,
which happens only when you press "Check for updates", or once a day if you
switch that on (it is off by default). A check asks the release server which
versions exist; it carries no account, no name, no identifier and no
telemetry. Downloads happen only when you press "Download and install".

## What SAV stores, and where

Everything stays on your machine, in `%LOCALAPPDATA%\SteamAccountVault\`:

| Data | Purpose |
|---|---|
| Your aliases, groups, favourites, colours, notes | Organising your own list. Aliases, groups and notes are encrypted with Windows DPAPI for your Windows account |
| Steam account names and SteamIDs | Matching your labels to Steam's accounts |
| Switch history (when, which outcome, verified or not) | The activity view |
| Backup copies of that database: `accounts.db.bak`, the one before it (`accounts.db.bak.1`), copies SAV sets aside during a recovery (names with `.kept-`, `.damaged-` or `before-rekey-` and a date), and unfinished ones (`.tmp`, `.new`) | Recovery if it is lost or damaged |
| A note that a backup still has to be protected (`accounts.db.owed`) | Finishing a recovery safely |
| Your settings: language, theme, view, app lock, daily update check (`accounts.settings.json`) | Remembering your choices |
| Downloaded update packages, the newest version seen and a note about an update in progress (`updates\`) | Updating safely |
| An error log, with identifiers removed before writing | Diagnosing faults |

The backup is of **SAV's own database only**. SAV takes no backup of any Steam
file, because it writes no Steam file.

## What SAV never stores

Passwords. Steam Guard codes. Authentication tokens. Cookies. Session files.
Anything read from Steam's `ssfn*` files or token caches — none of which SAV
opens at all.

The type that models a saved account has no field that could hold a credential,
and a test enforces it.

## Telemetry

None. Not disabled by default — **absent**. There is no analytics library, no
crash reporter and no identifier generated for you. The update check is not
telemetry: it reports nothing, and is described exactly below.

## What leaves your machine

In normal operation, nothing about you.

### The update check (1.0.3 and later)

When you ask for it (or once a day, only if you turned that on in Settings),
SAV makes HTTPS requests to GitHub, to the release repository built into SAV:

| Request | What it sends |
|---|---|
| The list of releases (`api.github.com`) | The request itself, and the header `User-Agent: SteamAccountVault-Updater/1`. |
| The release description and its signature (`github.com`) | The same. |
| The package, only after you press "Download and install" | The same. |

No account name, SteamID, alias, group, note, Windows user name, machine name,
install path, version history or identifier is sent. No cookie is stored or
sent, and no credentials are used. Like any web request, it reveals your IP
address and the time to GitHub, under GitHub's privacy statement; SAV cannot
prevent that, and it is why the daily check is off unless you turn it on.

The release source built into 1.0.3 is `github.com/sav-tools/SteamAccountVault`.
A build made from the source code with no release source set makes no request
at all, and Settings says so. Details of what is checked and refused are in
`UPDATE_SECURITY_DESIGN.md`.

### The diagnostic report

The only way data leaves is if **you choose** to copy a diagnostic report and
send it somewhere. That report is deliberately sanitised: no passwords, tokens
or cookies, and account identifiers reduced to the last four digits of the Steam
ID. Account names and persona names are excluded from it entirely.

### How that is achieved, and its limit

This matters, because "sanitised" is easy to claim and worth being precise about.

The report is built field by field, and the fields that would carry an account
name, a persona name or a full ID are never written into it — the masking is at
the source, not a cleanup pass. A second pass then runs over the finished text
as a backstop, in case a field is added later without thought. That pass is
**deliberately narrow**: it replaces full SteamID64s, which have an unmistakable
shape, and the specific AccountIDs SAV knows are yours. It does not try to find
arbitrary text.

That is a choice, not an oversight. An earlier version blanked any 9–10 digit
number as a possible AccountID and ate the Steam client build number — the one
field a diagnostic report exists to show. A redaction rule that quietly corrupts
the report is worse than none, because it hides what the reader is looking for.

The same reasoning applies to **your labels**. Your aliases, groups and notes are
free text, so no pattern can recognise them, and scrubbing them out of finished
text would mean deleting any word that happened to match. So SAV keeps them out
of the places that get shared instead: the report never includes them, and
validation messages that quote a label — "the alias 'X' is already in use" — are
shown to you in the window and **withheld from `errors.log`**, which records the
error type without the message. The error log is also redacted again when it is
read back into a report, in case an older line predates these rules.

The limit, stated plainly: if you type an account name or an alias into the
**notes** field of a record, that is your text in your database. SAV does not
put it in a report, but SAV also cannot recognise it as sensitive.

## Steam's own privacy

SAV asks Steam to start and tells it which account to use. What Steam then does
— connecting to Valve's servers, syncing, telemetry of its own — is Steam's
behaviour, governed by Valve's privacy policy, and outside SAV's control or
visibility.

## Removing everything

Uninstall SAV from Windows Settings and choose **Delete my SAV data** when asked;
it is kept unless you do. If another program is using one of the files, or Windows
does not allow it to be deleted, the uninstaller tells you that something is left;
delete the folder yourself then. For a portable copy, delete the folder you unzipped it
into and `%LOCALAPPDATA%\SteamAccountVault`. That is all of it. Your Steam accounts and
sessions are untouched, because SAV never held them.

## Children

SAV is a utility for managing accounts you already own. It collects nothing from
anyone.

## Changes

Any change to this policy will be recorded in `CHANGELOG.md`. 1.0.3 is such a
change: SAV gained the update check described above, a deliberate and
documented decision. Any further network capability would be recorded the same
way, never added quietly.
