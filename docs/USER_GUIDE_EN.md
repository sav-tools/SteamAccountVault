# Steam Account Vault — User Guide

Version 1.0.4

---

## 1. Before you start

SAV switches between Steam accounts **you have already signed in to**. It cannot
sign in for you, and it never asks for a password.

For each account you want to switch to, do this once in the official Steam
client:

1. Open Steam and sign in to the account.
2. Complete Steam Guard if asked.
3. Make sure **"Remember my password"** is ticked.

That is what creates the remembered session SAV reuses. Without it, switching to
that account will land you at Steam's sign-in screen — SAV will tell you so
rather than pretend it worked.

---

## 2. First run

- **Installed version:** run the installer. It offers a desktop shortcut, and
  its last page can start SAV for you. Later, open *Steam Account Vault* from
  the desktop or the Start menu.
- **Portable version:** unzip it anywhere and run `SteamAccountVault.exe`.
  Nothing is installed.

SAV reads Steam's remembered-account list and shows what it finds.

**Want a look round first?** Run `SteamAccountVault.exe --mock`. That uses twelve
invented accounts and does not touch Steam at all.

### What you see

| Area | What it tells you |
|---|---|
| Six tiles at the top | How many accounts Steam lists, how many of those it remembers, start offline or need authentication, then SAV records Steam no longer lists (**Previously Remembered**) and records that name no Steam account (**Unlinked Records**) |
| The wide panel | Which account is active **right now**, read from Steam |
| The grid | One card per account, with its status and a Switch button |
| Bottom-left | Whether the Steam client is running |

---

## 3. Switching accounts

Click **Switch** on any card. SAV then:

1. **Checks Steam's status** — and refuses if a game is running.
2. **Closes Steam safely** — it asks Steam to shut down and waits for it,
   including every helper process. It never force-closes anything.
3. **Starts Steam** pointed at your chosen account.
4. **Verifies** which account actually became active.

A normal switch takes about **9–10 seconds**.

### Reading the result

| Result | Meaning |
|---|---|
| **Verified** (green) | The account is signed in and active. Confirmed. |
| **Switched, signed in offline** (green) | The account starts in offline mode, and SAV confirmed the offline sign-in from Steam's own new login record. |
| **Unverified** (amber) | Steam selected the account, but SAV could not confirm a sign-in. |
| **Authentication required** (amber) | Steam is asking you to sign in. Do it in Steam — SAV never handles credentials. |
| **A different account became active** | Something else happened. Nothing is broken; open Steam and pick the account you want. |
| **Steam did not come back up** | Steam failed to restart. Open it manually. |

**Only green means verified.** Everything else says what it does not know. That
is deliberate — the tool this replaces reported success without checking, which
is why switches appeared to silently do nothing.

### If you cancel

Press **Cancel** while a switch is running.

- **Before Steam is started again,** SAV tries to put your previous account
  selection back if it had changed, and tells you if it could not. If Steam was
  closed, open it when you are ready.
- **After Steam has started,** cancelling only stops SAV checking the result.

If SAV says the result is unverified, or that your selection could not be put
back, open Steam and check which account is signed in.

---

## 4. Organising accounts

- **Search** by display name, Steam account name, or group.
- **Favourite** an account with the star. Favourites come first and appear in
  the tray menu.
- **Group** accounts and filter by group.
- **Alias** an account to whatever name you prefer.

All of this is SAV's own data, and **none of it changes anything in Steam**. To
hide an account you do not need, open **Edit…** and choose **Archive**; its
record is kept, and you can show and restore it later. The only records you can
delete from SAV are *Unlinked* ones, described below.

### Previously Remembered and Unlinked

A card with no Switch button is one of two things:

- **Previously Remembered** — SAV knows which Steam account it is, and Steam
  no longer lists it. Your details are kept. Use **Open Steam to sign in** and
  sign in once in the official client; it comes back.
- **Unlinked** — the record does not say which Steam account it belongs to.
  Steam did not remove anything: there was never an account behind it. Records
  carried over from the early 0.3–0.5 previews look like this.
  - **Link…** asks which Steam account it belongs to. Accounts with a similar
    name are marked *Possible match*, but nothing is chosen for you. If that
    account already has its own record, the two are **merged**: anything only
    one of them has is kept, and for each detail they disagree on (name, group,
    notes, colour, favourite, archived) you pick which to keep — for notes you
    can keep both.
  - **Delete…** removes the record from SAV after you confirm. Steam is not
    touched.

---

## 5. The tray

SAV sits in the notification area. On Windows 11 it may start in the overflow
(the "^" arrow); drag it onto the taskbar to keep it visible.

Right-click it for the current account, quick switch, favourites, add account,
settings and exit. Closing the main window hides SAV to the tray rather than
quitting; use **Exit** in the tray menu to close it properly.

---

## 6. Adding an account

Click **Add Account**. The wizard walks you through it:

1. SAV opens Steam for you.
2. You sign in there and complete Steam Guard.
3. You come back and press **Refresh**.

There is no password box in this wizard, or anywhere else in SAV.

---

## 7. Arabic

Use the language button at the top of the window: **EN** or **عربي**. The whole
interface switches immediately, including the layout direction. No restart.

---

## 8. Diagnostics

**Diagnostics** shows Steam's state, the real Steam client build, SAV's database
health and the last check time, plus a full report you can copy or export.

The report contains **no password, token, cookie or full account identifier** —
accounts appear only as the last four digits of their Steam ID. Read it before
you share it when asking for help.

---

## 9. When something goes wrong

**"A game is running."** SAV will not switch while a game is open, and will not
close it for you. Quit the game first.

**Steam asks you to sign in after a switch.** The remembered session expired or
was revoked by Valve. Sign in again in Steam with "Remember my password" ticked;
SAV will pick it up on the next refresh.

**An account that starts offline ends as unverified.** SAV tries to confirm the
session from Steam's own login record. If it cannot, open Steam and check the
account. You do not need to change its offline preference in order to switch.

**The tray icon is missing.** Check the Windows 11 overflow arrow.

**SmartScreen may warn on first run.** The installer carries no Windows
Authenticode signature, although the update description is signed by this
project. Check the file's SHA-256 against `SHA256SUMS.txt`.

**Smart App Control blocks SAV.** Some Windows 11 PCs have this protection on.
It blocks unsigned programs it does not know, and offers no "run anyway", so
SAV cannot be installed or run there, portable version included.

---

## 10. Your data

| What | Where |
|---|---|
| Labels, groups, favourites, switch history | `%LOCALAPPDATA%\SteamAccountVault\accounts.db` |
| A backup of that database, refreshed at each start | `%LOCALAPPDATA%\SteamAccountVault\accounts.db.bak` |
| The backup before that one | `%LOCALAPPDATA%\SteamAccountVault\accounts.db.bak.1` |
| Error log | `%LOCALAPPDATA%\SteamAccountVault\errors.log` |
| Steam credentials | **With Steam, never with SAV** |

The backup covers **SAV's own database only** — your labels, groups and
history. SAV does not back up any Steam file, because it does not write any
Steam file: switching sets two values in the Windows registry, the account to
start with and the "remember" flag, and Steam manages its own sessions. If SAV's
database is ever missing or damaged, SAV tells you at startup and asks
before restoring; the damaged file is kept, never deleted. Your Steam accounts
are unaffected either way.

**To remove the installed version,** use Windows Settings > Apps. The uninstaller
asks what to do with SAV's local data. **Keep** is selected; **Delete** asks you
to confirm, and cannot be undone. A portable copy on the same Windows account
uses the same data, so close it first and expect it to lose that data too. Files
you put in the folder yourself are left alone. If a file of SAV's cannot be
deleted, the last message says so; it may hold a copy of your account list.
**To remove the portable version,** close it and delete its folder.

Choose Delete, or delete `%LOCALAPPDATA%\SteamAccountVault` by hand, **only** if
you also want to lose your labels, groups, history, settings and local backups, and keep a copy first if
you might need them. None of this deletes your Steam accounts.

---

## 11. Honest limits

Read [Known limitations](KNOWN_LIMITATIONS.md). In short: switching was tested on
one real computer, and no failures were provoked on real accounts. SAV has not
been tested on Windows 10 or on a second computer. Steam's behaviour is observed,
not promised — Valve can change it in any update, so SAV keeps a verified result
apart from one it could not confirm.

---

## 12. Updates

Open **Settings > Updates** and press **Check for updates**. You can also turn on
an optional daily check; it is off by default. A check sends no account details.

When a new version is available, press **Download and install**.

- **Installed version:** when the download has been verified, press **Install
  now**, then **Close SAV and install**.
- **Portable version:** SAV never installs over it. It downloads and verifies the
  new package and shows it to you; close SAV and extract it over your copy.

More: [how updates are verified](UPDATE_SECURITY_DESIGN.md) ·
[release notes](RELEASE_NOTES_1.0.4.md).
