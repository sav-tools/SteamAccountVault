# Third-party notices

Steam Account Vault (SAV) is released under the MIT licence (`LICENSE`). It is
built with, and its release packages contain, the components below. Each
remains under its own licence; the full texts are at the linked sources and in
the packages themselves.

SAV is an independent project. It is **not affiliated with, endorsed by, or
sponsored by Valve Corporation**. "Steam" and the Steam logo are trademarks of
Valve Corporation, used here only to say what the software works with.

## Shipped in the application

| Component | Version | Licence | Source |
|---|---|---|---|
| .NET runtime and Windows Desktop runtime (self-contained build) | 10.0.16 | MIT; the runtime's own third-party notices are in `THIRD-PARTY-NOTICES.TXT` of the .NET runtime | https://github.com/dotnet/runtime |
| CommunityToolkit.Mvvm | 8.4.0 | MIT | https://github.com/CommunityToolkit/dotnet |
| Microsoft.Data.Sqlite, Microsoft.Data.Sqlite.Core | 11.0.0 | MIT | https://github.com/dotnet/efcore |
| Microsoft.Extensions.DependencyInjection (+ .Abstractions) | 10.0.0 | MIT | https://github.com/dotnet/runtime |
| System.Security.Cryptography.ProtectedData | 10.0.0 | MIT | https://github.com/dotnet/runtime |
| SQLitePCLRaw (bundle_e_sqlite3, core, provider, config) | 3.0.5 | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| SQLite engine (native `e_sqlite3`, via the `SQLite` package) | 3.55.0 | Public domain | https://sqlite.org/copyright.html |

## Used to build the installer

| Component | Licence | Source |
|---|---|---|
| NSIS 3.13 (installer and uninstaller stubs) | zlib/libpng; the LZMA compression module used by SAV's installer is under the Common Public License 1.0, as stated in NSIS's `COPYING` | https://nsis.sourceforge.io |

## Used only by the tests (not shipped)

| Component | Version | Licence |
|---|---|---|
| xunit (and its analyzers, assert, core, runner) | 2.9.2 / 2.8.2 | Apache-2.0 |
| Microsoft.NET.Test.Sdk, Microsoft.TestPlatform.*, Microsoft.CodeCoverage | 17.11.1 | MIT |
| Newtonsoft.Json (test platform dependency) | 13.0.1 | MIT |

Versions are the ones pinned in the `packages.lock.json` files. When a
dependency changes, update this file in the same commit.
