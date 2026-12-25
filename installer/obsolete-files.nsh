; Files that an earlier SAV installed and this one does not, one exact path per
; line. The installer deletes them after the new files are in, so an upgrade
; leaves nothing behind that no uninstaller knows about: the uninstall list is
; generated from the CURRENT build only. They are also part of the rollback
; copy, so a failed upgrade puts them back.
;
; Exact names, never a wildcard: the folder may hold files the user put there.
; Add a line when a release stops shipping a file; keep the old lines, since a
; user may skip versions. tools\package.ps1 refuses a build that still ships a
; path named here, and tools\upgrade-test compares the upgraded folder with the
; new payload, which is what finds a missing line.

; .NET 10.0.15's debugger helper carries the runtime build in its name.
; Installed by 1.0.0 to 1.0.3.
!insertmacro ${EACHFILE} "mscordaccore_amd64_amd64_10.0.1526.53008.dll"
