# Steam Account Vault — User Guide

Version 1.0.2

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

Unzip the portable build anywhere and run `SteamAccountVault.exe`. SAV reads
Steam's remembered-account list and shows what it finds. Nothing is installed.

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
| **Switched, not signed in** (amber) | Steam selected the account but no session exists. Normal for accounts set to start offline. |
| **Authentication required** (amber) | Steam is asking you to sign in. Do it in Steam — SAV never handles credentials. |
| **A different account became active** | Something else happened. Nothing is broken; open Steam and pick the account you want. |
| **Steam did not come back up** | Steam failed to restart. Open it manually. |

**Only green means verified.** Everything else says what it does not know. That
is deliberate — the tool this replaces reported success without checking, which
is why switches appeared to silently do nothing.

### If you cancel

Press **Cancel** while a switch is running. Steam may already have been told to
shut down, so finish by opening Steam and choosing the account you want. Nothing
is left broken — the only things SAV changed are a registry username string and,
optionally, one marker per account.

---

## 4. Organising accounts

- **Search** by display name, Steam account name, or group.
- **Favourite** an account with the star. Favourites come first and appear in
  the tray menu.
- **Group** accounts and filter by group.
- **Alias** an account to whatever name you prefer.

All of this is SAV's own data. **Removing an account from SAV deletes nothing on
Steam** — it just stops SAV listing it.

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

Use the **EN / عربي** toggle at the top right. The whole interface switches
immediately, including the layout direction. No restart.

---

## 8. Diagnostics

**Diagnostics** shows Steam's state, the real Steam client build, SAV's database
health and the last check time, plus a full report you can copy.

The report contains **no password, token, cookie or full account identifier** —
accounts appear only as the last four digits of their Steam ID. It is safe to
share when asking for help.

---

## 9. When something goes wrong

**"A game is running."** SAV will not switch while a game is open, and will not
close it for you. Quit the game first.

**Steam asks you to sign in after a switch.** The remembered session expired or
was revoked by Valve. Sign in again in Steam with "Remember my password" ticked;
SAV will pick it up on the next refresh.

**An account always says "switched, not signed in."** It is almost certainly set
to start in offline mode. Open Steam, go online with that account once, and it
will verify normally afterwards.

**The tray icon is missing.** Check the Windows 11 overflow arrow.

**SmartScreen warns on first run.** These builds are not code-signed. Verify the
file against `SHA256SUMS.txt` if you want certainty.

---

## 10. Your data

| What | Where |
|---|---|
| Labels, groups, favourites, switch history | `%LOCALAPPDATA%\SteamAccountVault\accounts.db` |
| A backup of that database, refreshed at each start | `%LOCALAPPDATA%\SteamAccountVault\accounts.db.bak` |
| Error log | `%LOCALAPPDATA%\SteamAccountVault\errors.log` |
| Steam credentials | **With Steam, never with SAV** |

The backup covers **SAV's own database only** — your labels, groups and
history. SAV does not back up any Steam file, because it does not write any
Steam file: switching sets a registry value that Steam itself maintains. If
SAV's database is ever missing or damaged, SAV tells you at startup and asks
before restoring; the damaged file is kept, never deleted. Your Steam accounts
are unaffected either way.

To remove SAV completely: delete the folder you unzipped, and delete
`%LOCALAPPDATA%\SteamAccountVault`. Your Steam accounts are untouched.

---

## 11. Honest limits

Read [`KNOWN_LIMITATIONS.md`](KNOWN_LIMITATIONS.md). In short: the switching
works and is verified, but recovery has not been tested against a real induced
failure, there is no installer yet, and all real-world evidence comes from a
single machine with one Steam build. Steam's behaviour is observed, not
promised — Valve can change it in any update, and SAV is built to fail safely
and say so rather than guess.
