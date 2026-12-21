# Screenshots (SAV 1.0.3)

Rendered by SAV 1.0.3 itself (`--mock --screenshot <file> --size <w>x<h>`),
from its built-in demo data and a scripted demo updater
(`--demo-update=<state>`). No real account, machine or release server is
involved: the "9.9.9" release, its notes and its download size are synthetic,
and the demo never downloads or installs anything. The version shown in each
sidebar is the build that drew it.

## Main window

| English | Arabic (right to left) |
|---|---|
| ![All Accounts, English](main-en.png) | ![All Accounts, Arabic](main-ar.png) |

## The update card, in Settings

| State | What it shows |
|---|---|
| ![Update available](update-available-en.png) | **Available.** A newer release passed every check. Nothing is downloaded until you press *Download and install*. The sidebar shows *Update available*. |
| ![Downloading](update-downloading-en.png) | **Downloading**, with progress. The package is checked against the signed size and SHA-256 before it can be used. |
| ![Confirm](update-confirm-en.png) | **Confirm.** What will happen and what is kept, before SAV closes. |
| ![Portable copy](update-portable-en.png) | **Portable copy.** The verified zip is saved; SAV does not overwrite a portable folder itself. |
| ![Up to date](update-uptodate-en.png) | **Up to date.** |
| ![Release page only](update-linkonly-en.png) | **Release page only.** A repository is set but no signing key is pinned, so SAV links to the release page and never downloads. |
| ![Not configured](update-notconfigured-en.png) | **Not configured.** No update source is built in; the card says so and checks nothing. |
| ![Failed verification](update-invalid-en.png) | **Failed verification.** A release whose signature does not verify is not used at all; only the reason code is shown. |
| ![Updated](update-outcome-ok-en.png) | **Updated.** Shown only when the new version is running *and* the installer recorded that it finished. |
| ![Not installed](update-outcome-failed-en.png) | **Not installed.** The previous version was restored and is still in place. |

## Arabic

| | |
|---|---|
| ![Update available, Arabic](update-available-ar.png) | ![Confirm, Arabic](update-confirm-ar.png) |
| ![Failed verification, Arabic](update-invalid-ar.png) | ![Updated, Arabic](update-outcome-ok-ar.png) |

See [the update design](../UPDATE_SECURITY_DESIGN.md) for how each state is reached.
