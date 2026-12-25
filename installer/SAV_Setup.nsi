; Steam Account Vault — installer
;
; Deliberately a PER-USER install (no elevation). SAV never needs administrator
; rights to run, and asking for them at install time would contradict that.
; Everything goes under %LOCALAPPDATA%, exactly where the portable build writes,
; apart from the shortcuts: Start menu always, desktop if the user wants one.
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
; SAV's own data. A constant on purpose: the uninstaller can delete in here,
; so the path never comes from the registry or from $INSTDIR.
!define DATADIR     "$LOCALAPPDATA\${SHORTNAME}"
!define DESKTOPLINK "$DESKTOP\${APPNAME}.lnk"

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
!include "Sections.nsh"
!include "nsDialogs.nsh"

!define MUI_ABORTWARNING
!define MUI_ICON   "..\src\SAV.Desktop\Assets\sav.ico"
!define MUI_UNICON "..\src\SAV.Desktop\Assets\sav.ico"

!insertmacro MUI_PAGE_LICENSE "..\LICENSE"

!define MUI_COMPONENTSPAGE_SMALLDESC
!insertmacro MUI_PAGE_COMPONENTS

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
UninstPage custom un.DataPage un.DataPageLeave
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
; 1: leave the desktop exactly as it is (an update, or a silent upgrade).
Var DesktopLeave
; Uninstaller only. 1 after the user chose to delete SAV's data AND confirmed.
Var DeleteData
Var DataResult
Var RadioKeep
Var RadioDelete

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
  Call InitDesktopChoice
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
  StrCpy $DeleteData 0
FunctionEnd

; ------------------------------------------------- uninstall: keep or delete
; SAV's own data is kept unless the user picks "delete" on this page and then
; says yes to a question whose default is No. A silent uninstall never shows
; the page, so it always keeps the data, and there is no switch to change that.

; $R8 = 1 while any copy of SAV runs. The portable program uses the same data
; folder and is not $INSTDIR's executable, so CheckNotRunningBody cannot see it.
!macro SavIsRunning
  StrCpy $R8 0
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\${SHORTNAME}.SingleInstance") p .r0'
  ${If} $0 P<> 0
    System::Call 'kernel32::CloseHandle(p r0)'
    StrCpy $R8 1
  ${EndIf}
!macroend

; Everything SAV writes beside one of its databases, by the names it uses.
!macro DeleteDatabaseFiles BASE
  Delete "${DATADIR}\${BASE}.db-wal"
  Delete "${DATADIR}\${BASE}.db-shm"
  Delete "${DATADIR}\${BASE}.db-journal"
  Delete "${DATADIR}\${BASE}.db.tmp"
  Delete "${DATADIR}\${BASE}.db.new"
  Delete "${DATADIR}\${BASE}.db.kept-*"
  Delete "${DATADIR}\${BASE}.db.damaged-*"
  Delete "${DATADIR}\${BASE}.db.bak"
  Delete "${DATADIR}\${BASE}.db.bak.tmp"
  Delete "${DATADIR}\${BASE}.db.bak.new"
  Delete "${DATADIR}\${BASE}.db.bak.kept-*"
  Delete "${DATADIR}\${BASE}.db.bak.1"
  Delete "${DATADIR}\${BASE}.db.bak.1.tmp"
  Delete "${DATADIR}\${BASE}.db.bak.1.owed"
  Delete "${DATADIR}\${BASE}.db.bak.1.kept-*"
  Delete "${DATADIR}\${BASE}.settings.json"
  Delete "${DATADIR}\${BASE}.settings.json.tmp"
!macroend

Function un.DataPage
  StrCpy $DeleteData 0
  IfFileExists "${DATADIR}\*.*" +2 0
    Abort          ; nothing saved, nothing to ask
  !insertmacro MUI_HEADER_TEXT "Your SAV data" "Keep or delete what SAV saved on this PC."
  nsDialogs::Create 1018
  Pop $0
  ${NSD_CreateRadioButton} 0 0 100% 12u "&Keep my SAV data (recommended)"
  Pop $RadioKeep
  ${NSD_CreateLabel} 12u 13u -12u 26u "Your account list, labels, groups, notes, settings and local backups stay in ${DATADIR}. SAV finds them again if you reinstall it."
  Pop $0
  ${NSD_CreateRadioButton} 0 46u 100% 12u "&Delete my SAV data"
  Pop $RadioDelete
  ${NSD_CreateLabel} 12u 59u -12u 34u "Deletes all of it for good, including the local backups. A portable copy of SAV uses the same data and would lose it too."
  Pop $0
  ${NSD_CreateLabel} 0 102u 100% 26u "Steam is not touched either way. Your Steam accounts, remembered sign-ins and games stay as they are."
  Pop $0
  ${NSD_Check} $RadioKeep
  nsDialogs::Show
FunctionEnd

Function un.DataPageLeave
  StrCpy $DeleteData 0
  ${NSD_GetState} $RadioDelete $0
  ${If} $0 = ${BST_CHECKED}
    !insertmacro SavIsRunning
    ${If} $R8 = 1
      MessageBox MB_OK|MB_ICONEXCLAMATION "A copy of ${APPNAME} is running and is using this data. Close it, including the tray icon, and try again."
      Abort
    ${EndIf}
    MessageBox MB_YESNO|MB_ICONEXCLAMATION|MB_DEFBUTTON2 "Delete your SAV data for good?$\n$\nYour account list, labels, groups, notes, settings and local backups in$\n${DATADIR}$\nwill be deleted. This cannot be undone.$\n$\nYour Steam accounts are not affected." IDYES +2
      Abort        ; back to the page, nothing decided
    StrCpy $DeleteData 1
  ${EndIf}
FunctionEnd

; $R7 = 1 only for a real folder. A junction or link, or anything Windows will
; not describe, is 0: nothing is ever deleted THROUGH it.
!macro IsRealFolder PATH
  StrCpy $R7 0
  System::Call 'kernel32::GetFileAttributesW(w "${PATH}") i .r0'
  ${If} $0 <> -1
    IntOp $1 $0 & 0x400
    IntOp $2 $0 & 0x10
    ${If} $1 = 0
    ${AndIf} $2 <> 0
      StrCpy $R7 1
    ${EndIf}
  ${EndIf}
!macroend

; Deletes the files SAV creates, by name, then each folder only if that left
; it empty. Never RMDir /r: a file the user put there stays, and so does the
; folder around it. $DataResult says what happened, for the closing message.
Function un.DeleteSavData
  !insertmacro SavIsRunning
  ${If} $R8 = 1
    StrCpy $DataResult "running"
    Return
  ${EndIf}
  !insertmacro IsRealFolder "${DATADIR}"
  ${If} $R7 = 0
    StrCpy $DataResult "link"
    Return
  ${EndIf}

  ; The database first. If it is in use it stays, and so must every backup.
  Delete "${DATADIR}\accounts.db"
  IfFileExists "${DATADIR}\accounts.db" 0 +3
    StrCpy $DataResult "locked"
    Return
  !insertmacro DeleteDatabaseFiles "accounts"
  Delete "${DATADIR}\accounts.before-rekey-*.db*"
  Delete "${DATADIR}\demo.db"
  !insertmacro DeleteDatabaseFiles "demo"
  Delete "${DATADIR}\errors.log"
  Delete "${DATADIR}\errors.log.1"
  ; Left by the 0.3 to 0.5 previews; nothing reads them now.
  Delete "${DATADIR}\catalog.json"
  Delete "${DATADIR}\catalog.json.bak"
  Delete "${DATADIR}\catalog.json.lock"
  Delete "${DATADIR}\appearance.txt"
  Delete "${DATADIR}\appearance.txt.lock"

  !insertmacro IsRealFolder "${DATADIR}\updates"
  ${If} $R7 = 1
    Delete "${DATADIR}\updates\update-state.json"
    Delete "${DATADIR}\updates\update-state.json.tmp"
    Delete "${DATADIR}\updates\pending-update.json"
    Delete "${DATADIR}\updates\pending-update.json.tmp"
    Delete "${DATADIR}\updates\SAV_v*_Setup.exe"
    Delete "${DATADIR}\updates\SAV_v*_Setup.exe.partial"
    Delete "${DATADIR}\updates\SAV_v*_Portable_win-x64.zip"
    Delete "${DATADIR}\updates\SAV_v*_Portable_win-x64.zip.partial"
    RMDir "${DATADIR}\updates"
  ${EndIf}
  RMDir "${DATADIR}"
  StrCpy $DataResult "deleted"
  IfFileExists "${DATADIR}\*.*" 0 +2
    StrCpy $DataResult "left"
FunctionEnd

; ------------------------------------------------------------------ install

Section "${APPNAME}" SecMain
  SectionIn RO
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

Section "Desktop shortcut" SecDesktop
SectionEnd

; Always runs, because unticking the box on an upgrade must also remove the
; shortcut an earlier install made. "DesktopShortcut" records the choice: 1
; when the shortcut on the desktop is this installer's own, 0 when the user
; said no. Only a recorded shortcut is ever replaced or removed; a shortcut
; of the same name that the user made is theirs.
Section "-DesktopChoice"
  StrCmp $DesktopLeave 1 desktop_done
  ReadRegDWORD $0 HKCU "Software\${SHORTNAME}" "DesktopShortcut"
  ${If} ${SectionIsSelected} ${SecDesktop}
    ${If} $0 != 1
    ${AndIf} ${FileExists} "${DESKTOPLINK}"
      DetailPrint "A shortcut named ${APPNAME} is already on the desktop; left as it is."
    ${Else}
      SetOutPath "$INSTDIR"
      CreateShortCut "${DESKTOPLINK}" "$INSTDIR\${EXENAME}" "" "$INSTDIR\${EXENAME}" 0
      WriteRegDWORD HKCU "Software\${SHORTNAME}" "DesktopShortcut" 1
    ${EndIf}
  ${Else}
    ${If} $0 = 1
      Delete "${DESKTOPLINK}"
    ${EndIf}
    WriteRegDWORD HKCU "Software\${SHORTNAME}" "DesktopShortcut" 0
  ${EndIf}
  desktop_done:
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "The program and its Start menu entry."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Puts a ${APPNAME} icon on your desktop."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; How the "Desktop shortcut" box starts. New install: ticked. Upgrade: the
; earlier choice, and unticked if the user has since deleted the icon; ticked
; when there was no choice to make yet (1.0.3 and earlier). An update from
; inside SAV and a silent upgrade ask nobody, so they change nothing.
Function InitDesktopChoice
  StrCpy $DesktopLeave 0
  ${If} $UpdateMode = 1
    StrCpy $DesktopLeave 1
    Return
  ${EndIf}
  ReadRegStr $0 HKCU "${REGKEY}" "InstallLocation"
  StrCmp $0 "" initdesk_done
  ${If} ${Silent}
    StrCpy $DesktopLeave 1
    Return
  ${EndIf}
  ClearErrors
  ReadRegDWORD $0 HKCU "Software\${SHORTNAME}" "DesktopShortcut"
  IfErrors initdesk_done
  ${If} $0 = 0
  ${OrIfNot} ${FileExists} "${DESKTOPLINK}"
    !insertmacro UnselectSection ${SecDesktop}
  ${EndIf}
  initdesk_done:
FunctionEnd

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
  ReadRegDWORD $0 HKCU "Software\${SHORTNAME}" "DesktopShortcut"
  ${If} $0 = 1
    Delete "${DESKTOPLINK}"
  ${EndIf}

  ; The Uninstall entry is wholly ours, so it goes entirely.
  DeleteRegKey HKCU "${REGKEY}"

  ; Software\SteamAccountVault is NOT necessarily wholly ours -- it is the
  ; natural place for anything else to keep settings under the same name, and
  ; DeleteRegKey would take all of it. Remove only the values the installer
  ; writes, then drop the key just if nothing else is left. Same reasoning as
  ; the $INSTDIR ownership check above: delete what you put there, not what you
  ; happen to find.
  DeleteRegValue HKCU "Software\${SHORTNAME}" "InstallDir"
  DeleteRegValue HKCU "Software\${SHORTNAME}" "Version"
  DeleteRegValue HKCU "Software\${SHORTNAME}" "UpdateResult"
  DeleteRegValue HKCU "Software\${SHORTNAME}" "DesktopShortcut"
  DeleteRegKey /ifempty HKCU "Software\${SHORTNAME}"

  ; The user's own account list stays unless they chose otherwise and confirmed
  ; it. It is their data, it contains no credentials, and a reinstall should
  ; find it. The closing message says what is true NOW, not what was asked for.
  StrCpy $DataResult "kept"
  ${If} $DeleteData = 1
    Call un.DeleteSavData
  ${ElseIfNot} ${FileExists} "${DATADIR}\*.*"
    StrCpy $DataResult "none"
  ${EndIf}
  ${Switch} $DataResult
    ${Case} "none"
      StrCpy $R6 "Your Steam accounts are unaffected."
      ${Break}
    ${Case} "deleted"
      StrCpy $R6 "Your SAV data was deleted. Your Steam accounts are unaffected."
      ${Break}
    ${Case} "left"
      StrCpy $R6 "Your SAV data was deleted, but this folder still holds files that SAV did not create or could not delete:$\n${DATADIR}$\n$\nYour Steam accounts are unaffected."
      ${Break}
    ${Case} "running"
      StrCpy $R6 "Your SAV data was NOT deleted, because a copy of ${APPNAME} is running. It is still at:$\n${DATADIR}"
      ${Break}
    ${Case} "locked"
      StrCpy $R6 "Your SAV data was NOT deleted, because another program is using it. It is still at:$\n${DATADIR}"
      ${Break}
    ${Case} "link"
      StrCpy $R6 "Your SAV data was NOT deleted, because its folder is a link to somewhere else:$\n${DATADIR}"
      ${Break}
    ${Default}
      StrCpy $R6 "Your account list and backups were kept at:$\n${DATADIR}$\n$\nYour Steam accounts are unaffected."
  ${EndSwitch}
  DetailPrint "Removed. SAV data: $DataResult (${DATADIR})."
  IfSilent +2
    MessageBox MB_OK|MB_ICONINFORMATION "${APPNAME} has been removed.$\n$\n$R6"
  Return

  notours:
    ; Non-zero error level so a scripted uninstall can tell this apart from
    ; success instead of reporting a clean removal that never happened.
    SetErrorLevel 2
    DetailPrint "Refusing to clean $INSTDIR: no ${OWNERMARK}, so this installer did not create it."
    IfSilent +2
      MessageBox MB_OK|MB_ICONEXCLAMATION "This folder was not created by the ${APPNAME} installer, so NOTHING was deleted.$\n$\nIf you are sure you want it gone, remove it by hand:$\n$INSTDIR"
SectionEnd
