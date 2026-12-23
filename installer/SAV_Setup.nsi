; Steam Account Vault — installer
;
; Deliberately a PER-USER install (no elevation). SAV never needs administrator
; rights to run, and asking for them at install time would contradict that.
; Everything goes under %LOCALAPPDATA%, exactly where the portable build writes.
;
; Build with:
;   makensis /DVERSION=0.9.0 /DSOURCE=<publish dir> installer\SAV_Setup.nsi

Unicode true
ManifestDPIAware true

!ifndef VERSION
  !define VERSION "0.9.0"
!endif
!ifndef SOURCE
  !define SOURCE "..\publish\portable"
!endif
!ifndef OUTFILE
  !define OUTFILE "..\release\SAV_v${VERSION}_Setup.exe"
!endif

; APPNAME and SHORTNAME can be overridden at build time ONLY to give an
; isolated test build its own folder, registry keys and Start-menu entry, so
; an end-to-end update test can never touch a real installation. Release
; builds never pass them.
!ifndef APPNAME
  !define APPNAME   "Steam Account Vault"
!endif
!ifndef SHORTNAME
  !define SHORTNAME "SteamAccountVault"
!endif
!define PUBLISHER   "sav-tools"
!define EXENAME     "SteamAccountVault.exe"
!define REGKEY      "Software\Microsoft\Windows\CurrentVersion\Uninstall\${SHORTNAME}"
; Written into $INSTDIR to mark it as a directory this installer created.
!define OWNERMARK   ".sav-install"

Name "${APPNAME} ${VERSION}"
OutFile "${OUTFILE}"
; Per-user: no UAC prompt, no machine-wide changes.
RequestExecutionLevel user
InstallDir "$LOCALAPPDATA\Programs\${SHORTNAME}"
InstallDirRegKey HKCU "Software\${SHORTNAME}" "InstallDir"
; A file that cannot be written must fail the install, never be skipped: a
; silent update that skipped a locked DLL would report success over a mix of
; old and new files. With this off the only choices are retry and cancel,
; and a cancelled update restores the previous files (.onInstFailed).
AllowSkipFiles off
SetCompressor /SOLID lzma
ShowInstDetails show
ShowUnInstDetails show

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"

!define MUI_ABORTWARNING
!define MUI_ICON   "..\src\SAV.Desktop\Assets\sav.ico"
!define MUI_UNICON "..\src\SAV.Desktop\Assets\sav.ico"

!insertmacro MUI_PAGE_LICENSE "..\LICENSE"

; Validate the chosen directory when the user leaves the page, NOT in
; .onVerifyInstDir. That callback can only grey out the Next button, which
; leaves someone staring at a disabled button with no idea why -- and it fires
; on every keystroke, so it cannot show a message either. Here the user gets
; the reason and stays on the page to pick somewhere else.
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE DirectoryLeave
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES

!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXENAME}"
!define MUI_FINISHPAGE_RUN_TEXT "Start ${APPNAME}"
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR\KNOWN_LIMITATIONS.md"
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Read the known limitations first"
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName"     "${APPNAME}"
VIAddVersionKey "FileDescription" "${APPNAME} installer"
VIAddVersionKey "FileVersion"     "${VERSION}"
VIAddVersionKey "ProductVersion"  "${VERSION}"
VIAddVersionKey "CompanyName"     "${PUBLISHER}"
VIAddVersionKey "LegalCopyright"  "Copyright (c) 2026 sav-tools, MIT licence"

; ---------------------------------------------------------------------------
; Refuse to run alongside a live copy: overwriting a running executable fails
; halfway and leaves a broken install.
;
; Uses bundled functionality only, no third-party plugin. A running executable
; is locked against writing, so if it cannot be opened for append it is in use.
; That tests exactly the thing that would break, rather than enumerating
; process names.
; ---------------------------------------------------------------------------
!macro CheckNotRunningBody
  IfFileExists "$INSTDIR\${EXENAME}" 0 notrunning_done
    ClearErrors
    FileOpen $0 "$INSTDIR\${EXENAME}" a
    IfErrors notrunning_busy
    FileClose $0
    Goto notrunning_done
  notrunning_busy:
    ; IfSilent guards every MessageBox in this script. NSIS does NOT suppress
    ; dialogs under /S, so an unguarded one hangs a silent run forever waiting
    ; on a click nobody will make. QuietUninstallString is "Uninstall.exe /S",
    ; which Windows' own Apps settings may invoke, so that hang was reachable.
    SetErrorLevel 2
    IfSilent +2
      MessageBox MB_OK|MB_ICONEXCLAMATION "${APPNAME} is running. Close it, including the tray icon, and try again."
    Abort
  notrunning_done:
!macroend

; ---------------------------------------------------------------------------
; Refuse any directory where a later uninstall would destroy the user's files.
;
; The uninstall section deletes by PATTERN inside $INSTDIR ("*.dll", "*.json",
; "*.md", and RMDir /r over fourteen named subfolders). That is only safe while
; $INSTDIR is a directory this installer owns. Pointed at Documents it would
; take the user's own .json and .md files, plus any folder of theirs that
; happens to be named "ru" or "it". So the choice is constrained where it is
; made, and verified again at uninstall time via ${OWNERMARK}.
;
; The check sets $R9 to a reason, or to "" when the directory is acceptable,
; and decides nothing itself. The GUI path turns a reason into a message; the
; silent path turns it into exit code 2. It has to be shared because a silent
; install with an explicit /D never reaches the directory page at all, so a
; check living only there would let "/S /D=C:\Users\me\Documents" straight
; through. Labels are function-scoped in NSIS, so one macro serves both.
; ---------------------------------------------------------------------------
!macro CheckInstDirBody
  StrCpy $R9 "Windows uses this folder for your own files."
  StrCmp $INSTDIR "$DOCUMENTS"      vid_bad
  StrCmp $INSTDIR "$DESKTOP"        vid_bad
  StrCmp $INSTDIR "$PROFILE"        vid_bad
  StrCmp $INSTDIR "$WINDIR"         vid_bad
  StrCmp $INSTDIR "$PROGRAMFILES"   vid_bad
  StrCmp $INSTDIR "$PROGRAMFILES64" vid_bad
  StrCmp $INSTDIR "$LOCALAPPDATA"   vid_bad
  StrCmp $INSTDIR "$APPDATA"        vid_bad
  StrCmp $INSTDIR "$MUSIC"          vid_bad
  StrCmp $INSTDIR "$PICTURES"       vid_bad
  StrCmp $INSTDIR "$VIDEOS"         vid_bad

  ; A drive root such as "C:\" is three characters or fewer.
  StrCpy $R9 "That is the root of a drive."
  StrLen $0 $INSTDIR
  IntCmp $0 3 vid_bad vid_bad 0

  ; An existing directory is accepted only when it is already one of ours.
  ; Otherwise the install would scatter ~400 files in among whatever is there,
  ; and the uninstall would later delete by pattern among them.
  StrCpy $R9 "That folder already contains other files, and ${APPNAME} would have to delete by pattern inside it when uninstalling."
  IfFileExists "$INSTDIR\*.*" 0 vid_ok
    IfFileExists "$INSTDIR\${OWNERMARK}" vid_ok 0
    IfFileExists "$INSTDIR\${EXENAME}"   vid_ok 0
      FindFirst $1 $2 "$INSTDIR\*.*"
      vid_scan:
        StrCmp $2 "" vid_closeok
        StrCmp $2 "."  vid_next
        StrCmp $2 ".." vid_next
        ; A real entry that is not ours: the directory belongs to something else.
        FindClose $1
        Goto vid_bad
      vid_next:
        FindNext $1 $2
        Goto vid_scan
      vid_closeok:
        FindClose $1
        Goto vid_ok
  vid_bad:
    Goto vid_done
  vid_ok:
    StrCpy $R9 ""
  vid_done:
!macroend

; ---------------------------------------------------------------------------
; Update mode: /UPDATE, passed only by SAV's own updater after it has verified
; this installer's signed manifest entry, length and SHA-256.
;
;   * Waits up to 60 s for the running SAV to close, instead of refusing.
;   * Upgrades ONLY an existing installation this installer owns: with no
;     ownership marker in $INSTDIR it stops with error level 3, so an update
;     can never create a new installation (a portable copy is never turned
;     into an installed one).
;   * Copies the current program files aside before writing, and puts them
;     back if the install fails (.onInstFailed), error level 5.
;   * Starts SAV again afterwards, success or not, so the next SAV can judge
;     the result by the version that actually runs.
; The user's data folder is never part of any of this.
; ---------------------------------------------------------------------------
Var UpdateMode
Var FilesTouched

; The installer's own account of an update, read (and removed) by the next
; SAV start: "started:<v>" just before any program file is written,
; "installed:<v>" after the last one, "restored" or "restore-failed" from
; .onInstFailed. SAV reports Succeeded only with "installed:<target>" AND the
; target version running, so a power cut mid-copy reads as Unknown rather
; than as a success that merely happens to have the new main assembly.
!define UPDATEKEY "Software\${SHORTNAME}"

; Starts SAV from its own folder, so it never inherits this installer's
; working directory (the updater's staging folder) on its DLL search path.
!macro RelaunchSav
  IfFileExists "$INSTDIR\${EXENAME}" 0 +3
    SetOutPath "$INSTDIR"
    Exec '"$INSTDIR\${EXENAME}"'
!macroend

; Used by the generated rollback-prune.nsh: delete a file (or an emptied
; folder) of this version only when the previous version had no such path.
!macro PruneIfNew REL
  IfFileExists "$PLUGINSDIR\rollback\${REL}" +2 0
    Delete "$INSTDIR\${REL}"
!macroend
!macro PruneDirIfNew REL
  IfFileExists "$PLUGINSDIR\rollback\${REL}\*.*" +2 0
    RMDir "$INSTDIR\${REL}"
!macroend

Function .onInit
  StrCpy $UpdateMode 0
  StrCpy $FilesTouched 0
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/UPDATE" $R1
  IfErrors init_check
    StrCpy $UpdateMode 1
    ; No record from an earlier attempt may speak for this one.
    DeleteRegValue HKCU "${UPDATEKEY}" "UpdateResult"
    IfFileExists "$INSTDIR\${OWNERMARK}" 0 init_not_installed
    ; The folder SAV runs from (its uninstall InstallLocation) must be the
    ; folder this installer would write to, or the update could land in a
    ; second installation and report success from there.
    ReadRegStr $R3 HKCU "${REGKEY}" "InstallLocation"
    StrCmp $R3 $INSTDIR 0 init_not_installed
    ; Wait for SAV to close. Generous: closing can include a database write
    ; that may wait on its own timeout.
    StrCpy $R2 0
    init_wait:
      IfFileExists "$INSTDIR\${EXENAME}" 0 init_check
      ClearErrors
      FileOpen $0 "$INSTDIR\${EXENAME}" a
      IfErrors 0 init_free
      IntOp $R2 $R2 + 1
      IntCmp $R2 360 init_timeout
      Sleep 500
      Goto init_wait
    init_free:
      FileClose $0
      Goto init_check
    init_timeout:
      ; SAV never closed. Change nothing; start it in case it closes after all
      ; (a second copy only brings the running one to the front).
      SetErrorLevel 6
      !insertmacro RelaunchSav
      Abort
  init_not_installed:
    ; SAV has already closed to make way for this. Do not leave the user
    ; without it: start what is there, change nothing, and say why by exit code.
    SetErrorLevel 3
    !insertmacro RelaunchSav
    Abort
  init_check:
  !insertmacro CheckNotRunningBody
FunctionEnd

; Runs after ANY abort in the install section. Only if program files were
; actually being written does it put the previous ones back; an abort before
; that (folder refused, rollback copy failed) keeps its own exit code and has
; nothing to restore. In update mode SAV is started again either way.
Function .onInstFailed
  StrCmp $UpdateMode 1 0 failed_done
    StrCmp $FilesTouched 1 0 failed_restart
      ; Usually the write failed because something held a program file open
      ; (an antivirus scan, say). That file was never changed, but while it
      ; is still held the copy back reports an error for it, so try a few
      ; times before recording that the restore failed.
      StrCpy $R5 "restored"
      StrCpy $R4 0
      ; Step out of the folder the failed File was writing to. While it is this
      ; process's current directory, the copy back fails for that whole folder,
      ; on every try, even after the lock that caused the failure is gone.
      SetOutPath "$INSTDIR"
      failed_restore_try:
      ClearErrors
      CopyFiles /SILENT "$PLUGINSDIR\rollback\*.*" "$INSTDIR"
      IfErrors 0 failed_prune
        IntOp $R4 $R4 + 1
        IntCmp $R4 5 failed_restore_bad
        Sleep 1000
        Goto failed_restore_try
      failed_restore_bad:
        StrCpy $R5 "restore-failed"
      failed_prune:
      ; Files of the new version that the previous one did not have are not
      ; covered by the copy back; remove them so the folder holds only the
      ; previous version. Done even after a failed copy back: it only ever
      ; deletes what the previous version never had.
      ClearErrors
      !include "rollback-prune.nsh"
      IfErrors 0 +2
        StrCpy $R5 "restore-failed"
      WriteRegStr HKCU "${UPDATEKEY}" "UpdateResult" $R5
      SetErrorLevel 5
    failed_restart:
    !insertmacro RelaunchSav
  failed_done:
FunctionEnd

; Runs when the user presses Next on the directory page.
Function DirectoryLeave
  !insertmacro CheckInstDirBody
  StrCmp $R9 "" done
    MessageBox MB_OK|MB_ICONEXCLAMATION "${APPNAME} cannot install into:$\n$INSTDIR$\n$\n$R9$\n$\nChoose an empty or new folder instead."
    Abort          ; keeps the user on the directory page
  done:
FunctionEnd

Function un.onInit
  !insertmacro CheckNotRunningBody
FunctionEnd

; ------------------------------------------------------------------ install

Section "Install"
  ; Re-check here, because a silent install never shows the directory page.
  !insertmacro CheckInstDirBody
  StrCmp $R9 "" dirok
    SetErrorLevel 2
    DetailPrint "Refusing $INSTDIR: $R9"
    IfSilent +2
      MessageBox MB_OK|MB_ICONEXCLAMATION "${APPNAME} cannot install into:$\n$INSTDIR$\n$\n$R9"
    Abort
  dirok:

  ; Update mode keeps the current program files until the new ones are in.
  ; If the copy cannot be made, nothing is overwritten.
  StrCmp $UpdateMode 1 0 rollback_done
    InitPluginsDir
    CreateDirectory "$PLUGINSDIR\rollback"
    ClearErrors
    CopyFiles /SILENT "$INSTDIR\*.*" "$PLUGINSDIR\rollback"
    IfErrors 0 rollback_done
      SetErrorLevel 4
      DetailPrint "Could not keep a copy of the current program files; nothing was changed."
      Abort
  rollback_done:

  StrCmp $UpdateMode 1 0 +3
    WriteRegStr HKCU "${UPDATEKEY}" "UpdateResult" "started:${VERSION}"
    StrCpy $FilesTouched 1

  SetOutPath "$INSTDIR"
  SetOverwrite on

  ; The whole self-contained publish, including the runtime subfolders.
  File /r "${SOURCE}\*.*"

  ; What earlier versions installed and this one does not. After the new files,
  ; so a failed copy never reaches it; a failed update's rollback copy has them.
  !include "obsolete-files.nsh"

  ; Marks this directory as one the installer created. The uninstaller refuses
  ; to delete anything without it, so its patterns can never run over a folder
  ; it did not make -- not through a stale InstallDir registry value, not
  ; through a hand-edited UninstallString, not through a copied Uninstall.exe.
  FileOpen $0 "$INSTDIR\${OWNERMARK}" w
  FileWrite $0 "${APPNAME} ${VERSION}$\r$\n"
  FileWrite $0 "Created by the installer. The uninstaller will not clean up without this file.$\r$\n"
  FileClose $0

  WriteRegStr HKCU "Software\${SHORTNAME}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\${SHORTNAME}" "Version"    "${VERSION}"

  CreateDirectory "$SMPROGRAMS\${APPNAME}"
  CreateShortCut  "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk" "$INSTDIR\${EXENAME}" "" "$INSTDIR\${EXENAME}" 0
  CreateShortCut  "$SMPROGRAMS\${APPNAME}\Uninstall ${APPNAME}.lnk" "$INSTDIR\Uninstall.exe"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; Appear in Settings > Apps, under the current user only.
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  WriteRegStr   HKCU "${REGKEY}" "DisplayName"     "${APPNAME}"
  WriteRegStr   HKCU "${REGKEY}" "DisplayVersion"  "${VERSION}"
  WriteRegStr   HKCU "${REGKEY}" "Publisher"       "${PUBLISHER}"
  WriteRegStr   HKCU "${REGKEY}" "DisplayIcon"     "$INSTDIR\${EXENAME}"
  WriteRegStr   HKCU "${REGKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr   HKCU "${REGKEY}" "UninstallString" "$\"$INSTDIR\Uninstall.exe$\""
  WriteRegStr   HKCU "${REGKEY}" "QuietUninstallString" "$\"$INSTDIR\Uninstall.exe$\" /S"
  WriteRegDWORD HKCU "${REGKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${REGKEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${REGKEY}" "EstimatedSize" "$0"

  ; Update mode: record completion, then start the upgraded SAV. It reports
  ; success only with this record AND the target version running.
  StrCmp $UpdateMode 1 0 update_done
    WriteRegStr HKCU "${UPDATEKEY}" "UpdateResult" "installed:${VERSION}"
    !insertmacro RelaunchSav
  update_done:
SectionEnd

; ---------------------------------------------------------------- uninstall

; Removes one subdirectory of $INSTDIR if it exists.
Section "Uninstall"
  ; Refuse outright to touch a directory this installer did not create. Without
  ; this gate every pattern below would run inside whatever folder $INSTDIR
  ; happens to name, and $INSTDIR comes from the registry or the command line.
  IfFileExists "$INSTDIR\${OWNERMARK}" 0 notours

  ; Remove only what the installer put here. $INSTDIR is NOT deleted blindly:
  ; if the user chose an existing folder, RMDir /r would take their files too.
  ;
  ; The satellite resource folders the .NET publish creates, one per culture,
  ; must be named explicitly. The first version of this uninstaller deleted only
  ; root-level DLLs and left 157 files behind — found by actually running an
  ; uninstall and counting, not by reading the script.
  ; Every path this build installs, one Delete per file and a NON-recursive
  ; RMDir per directory, deepest first. Generated by tools/package.ps1 from
  ; the very tree the installer packs with File /r above, so the two cannot
  ; drift apart.
  ;
  ; This replaced wildcard deletes (*.dll *.exe *.json *.md *.pdb) and
  ; RMDir /r over fourteen hardcoded culture folders. A canary install showed
  ; exactly what those cost: a user's own other.exe, mydata.json and
  ; de\mine.txt were deleted along with SAV. The install-time guard already
  ; refuses to SHARE a folder, but it cannot stop someone putting a file in
  ; afterwards, and "uninstalling never deletes unrelated user files" has to
  ; hold then too.
  ;
  ; A missing manifest is a build failure here, not a silent fall back to
  ; wildcards -- that is deliberate.
  !include "uninstall-files.nsh"

  Delete "$INSTDIR\${OWNERMARK}"
  Delete "$INSTDIR\Uninstall.exe"

  ; Only succeeds if the directory is now empty. If the user installed into a
  ; folder of their own, their files stay and the folder stays with them.
  RMDir "$INSTDIR"

  Delete "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk"
  Delete "$SMPROGRAMS\${APPNAME}\Uninstall ${APPNAME}.lnk"
  RMDir  "$SMPROGRAMS\${APPNAME}"

  ; The Uninstall entry is wholly ours, so it goes entirely.
  DeleteRegKey HKCU "${REGKEY}"

  ; Software\SteamAccountVault is NOT necessarily wholly ours -- it is the
  ; natural place for anything else to keep settings under the same name, and
  ; DeleteRegKey would take all of it. Remove only the two values the installer
  ; writes, then drop the key just if nothing else is left. Same reasoning as
  ; the $INSTDIR ownership check above: delete what you put there, not what you
  ; happen to find.
  DeleteRegValue HKCU "Software\${SHORTNAME}" "InstallDir"
  DeleteRegValue HKCU "Software\${SHORTNAME}" "Version"
  DeleteRegValue HKCU "Software\${SHORTNAME}" "UpdateResult"
  DeleteRegKey /ifempty HKCU "Software\${SHORTNAME}"

  ; The user's own account list is deliberately LEFT BEHIND. It is their data,
  ; it contains no credentials, and a reinstall should find it. The uninstaller
  ; says where it is rather than deleting it silently.
  DetailPrint "Removed. Account list kept at $LOCALAPPDATA\${SHORTNAME}."
  IfSilent +2
    MessageBox MB_OK|MB_ICONINFORMATION "${APPNAME} has been removed.$\n$\nYour account list and backups were kept at:$\n$LOCALAPPDATA\${SHORTNAME}$\n$\nDelete that folder if you want them gone. Your Steam accounts are unaffected."
  Return

  notours:
    ; Non-zero error level so a scripted uninstall can tell this apart from
    ; success instead of reporting a clean removal that never happened.
    SetErrorLevel 2
    DetailPrint "Refusing to clean $INSTDIR: no ${OWNERMARK}, so this installer did not create it."
    IfSilent +2
      MessageBox MB_OK|MB_ICONEXCLAMATION "This folder was not created by the ${APPNAME} installer, so NOTHING was deleted.$\n$\nIf you are sure you want it gone, remove it by hand:$\n$INSTDIR"
SectionEnd
