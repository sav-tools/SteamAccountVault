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
; Looking before touching. Every path the installer or uninstaller is about to
; write or delete inside the program folder is looked at first. Through a link
; the same operation would land on somebody else's file, and a path Windows
; will not describe is treated the same way: nothing is changed at all.
;
; Only the program folder itself and what is inside it. A linked folder ABOVE it
; (a profile moved to another drive, say) is a normal setup, and the ownership
; mark inside still shows whose folder it is.
; ---------------------------------------------------------------------------
Var BadPath
Var BadWhy

!macro PathTools UN
; $R1: a full path. $R2 becomes none, file, dir, link or unknown. Uses $0, $1.
Function ${UN}LookAt
  System::Call 'kernel32::GetFileAttributesW(w R1) i .r0 ?e'
  Pop $1
  ${If} $0 = -1
    ; Only "file not found" and "path not found" mean that nothing is there.
    ${If} $1 = 2
    ${OrIf} $1 = 3
      StrCpy $R2 "none"
    ${Else}
      StrCpy $R2 "unknown"
    ${EndIf}
    Return
  ${EndIf}
  IntOp $1 $0 & 0x400
  ${If} $1 <> 0
    StrCpy $R2 "link"
    Return
  ${EndIf}
  IntOp $1 $0 & 0x10
  ${If} $1 <> 0
    StrCpy $R2 "dir"
  ${Else}
    StrCpy $R2 "file"
  ${EndIf}
FunctionEnd

; Keeps the first path in $BadPath that must not be written or deleted through.
Function ${UN}GuardOne
  StrCmp $BadPath "" 0 guard_done
  Call ${UN}LookAt
  ${If} $R2 == "link"
    StrCpy $BadPath $R1
    StrCpy $BadWhy "This is a link to another place"
  ${ElseIf} $R2 == "unknown"
    StrCpy $BadPath $R1
    StrCpy $BadWhy "Windows does not let ${APPNAME} check this"
  ${EndIf}
  guard_done:
FunctionEnd

Function ${UN}CheckProgramPaths
  StrCpy $BadPath ""
  StrCpy $R1 $INSTDIR
  Call ${UN}GuardOne
  !define EACHFILE "GuardPath '${UN}'"
  !define EACHDIR  "GuardPath '${UN}'"
  !include "program-dirs.nsh"
  !include "program-files.nsh"
  !include "obsolete-files.nsh"
  !insertmacro ${EACHFILE} "${OWNERMARK}"
  !insertmacro ${EACHFILE} "Uninstall.exe"
  !undef EACHFILE
  !undef EACHDIR
FunctionEnd
!macroend

!macro GuardPath UN REL
  StrCpy $R1 "$INSTDIR\${REL}"
  Call ${UN}GuardOne
!macroend

!insertmacro PathTools ""
!insertmacro PathTools "un."

; ---------------------------------------------------------------------------
; Refuse to run alongside a live copy: overwriting a running executable fails
; halfway and leaves a broken install.
;
; Uses bundled functionality only, no third-party plugin. A running executable
; is locked against writing, so if it cannot be opened for append it is in use.
; That tests exactly the thing that would break, rather than enumerating
; process names.
; ---------------------------------------------------------------------------
!macro CheckNotRunningBody UN
  ; Not through a link: opening for append can even create what it points at.
  ; The path check that follows refuses it.
  StrCpy $R1 "$INSTDIR\${EXENAME}"
  Call ${UN}LookAt
  StrCmp $R2 "file" 0 notrunning_done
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
; The uninstall section deletes about 420 named files inside $INSTDIR. That is
; only safe while $INSTDIR is a directory this installer owns. So the choice is
; constrained where it is made, and verified again at uninstall time via
; ${OWNERMARK}.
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

  StrCpy $R1 $INSTDIR
  Call LookAt
  StrCmp $R2 "none" vid_ok
  StrCpy $R9 "That folder is a link to another place."
  StrCmp $R2 "link" vid_bad
  StrCpy $R9 "Windows does not let ${APPNAME} look at that folder."
  StrCmp $R2 "unknown" vid_bad
  StrCpy $R9 "That is a file, not a folder."
  StrCmp $R2 "file" vid_bad
  ; A folder that will not be listed must not pass for an empty one.
  StrCpy $R9 "Windows does not let ${APPNAME} look into that folder."
  ClearErrors
  FindFirst $1 $2 "$INSTDIR\*.*"
  IfErrors vid_bad
  FindClose $1

  ; An existing directory is accepted only when it is already one of ours.
  ; Otherwise the install would scatter ~400 files in among whatever is there,
  ; and the uninstall would later delete among them.
  StrCpy $R9 "That folder already contains other files. ${APPNAME} needs a folder of its own."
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
;   * Puts the previous program files back if the install fails, like every
;     upgrade (below), and records which of the two happened for SAV to read.
;   * Starts SAV again afterwards, so that it can judge the result by the version
;     that actually runs. Not when the previous version could not be put back
;     completely: then it says how to repair it, and starts nothing.
; The user's data folder is never part of any of this.
; ---------------------------------------------------------------------------
Var UpdateMode
; 0: nothing written yet. 1: writing. 2: files and registration are complete.
Var FilesTouched
; 1: a SAV was in $INSTDIR before this setup wrote anything.
Var HadInstall
Var FolderWasThere
Var SaveFailed
; Files and registry values that a failed setup could not put back.
Var RestoreLeft
; One byte per path in the order of the lists below: 1 if a file was there before
; this setup. Kept in memory, so that a copy that has disappeared is noticed.
Var WasThere
Var ListPos
!define WASTHERE_SIZE 65536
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

; ---------------------------------------------------------------------------
; Rollback, for EVERY setup: an update from inside SAV, an upgrade by hand, a
; silent one, and a first install.
;
; Before the first byte is written, each path this setup will write or delete is
; copied aside if it exists. If anything then fails, or the user cancels, each
; is copied back, and each that was not there before is deleted. Path by path,
; and only those paths: other files in the folder are the user's.
; "Was not there before" is remembered ($WasThere), not concluded from a missing
; copy: the copies lie in the temporary folder, where other programs clean up.
; The registration is written after all files, and put back the same way. The
; shortcuts come last, when nothing can fail any more.
; ---------------------------------------------------------------------------
!macro SaveDir REL
  StrCpy $R1 "$INSTDIR\${REL}"
  Call LookAt
  StrCmp $R2 "dir" 0 +2
    CreateDirectory "$PLUGINSDIR\rollback\${REL}"
!macroend
!macro SaveFile REL
  StrCpy $R3 "${REL}"
  Call SaveOne
!macroend
!macro RestoreFile REL
  StrCpy $R3 "${REL}"
  Call RestoreOne
!macroend
!macro RestoreDir REL
  StrCpy $R1 "$INSTDIR\${REL}"
  Call LookAt
  ${If} $R2 == "dir"
  ${AndIfNot} ${FileExists} "$PLUGINSDIR\rollback\${REL}\*.*"
    RMDir "$INSTDIR\${REL}"
  ${EndIf}
!macroend
!macro DropFile REL
  Delete "$INSTDIR\${REL}"
!macroend
!macro DropDir REL
  RMDir "$INSTDIR\${REL}"
!macroend

Function SaveOne
  IntOp $ListPos $ListPos + 1
  StrCpy $R1 "$INSTDIR\$R3"
  Call LookAt
  StrCmp $R2 "none" save_done
  ; A folder where a file belongs: nothing to keep. Writing that file fails
  ; later, and the folder stays.
  StrCmp $R2 "dir" save_done
  StrCpy $0 0
  StrCmp $R2 "file" 0 save_bad
  StrCmp $WasThere 0 save_bad
  IntCmp $ListPos ${WASTHERE_SIZE} save_bad 0 save_bad
  IntPtrOp $1 $WasThere + $ListPos
  System::Call '*$1(&i1 1)'
  System::Call 'kernel32::CopyFileW(w R1, w "$PLUGINSDIR\rollback\$R3", i 0) i .r0'
  save_bad:
  ${If} $0 = 0
    StrCpy $SaveFailed 1
  ${EndIf}
  save_done:
FunctionEnd

; $R2 = "bad" when $INSTDIR\$R3, or a folder on the way to it from $INSTDIR on, is a
; link or cannot be examined; otherwise what LookAt says about it. Changes $R1 to
; the full path.
Function LookAgain
  StrLen $R7 $INSTDIR
  StrCpy $R5 "$INSTDIR\$R3"
  again_up:
    ${GetParent} $R5 $R5
    StrLen $R8 $R5
    IntCmp $R8 $R7 0 again_file 0
    StrCpy $R1 $R5
    Call LookAt
    StrCmp $R2 "link" again_bad
    StrCmp $R2 "unknown" again_bad
    Goto again_up
  again_file:
  StrCpy $R1 "$INSTDIR\$R3"
  Call LookAt
  StrCmp $R2 "link" again_bad
  StrCmp $R2 "unknown" 0 again_done
  again_bad:
    StrCpy $R2 "bad"
  again_done:
FunctionEnd

; $R2 = 1 when the copy of $R3 and the file at $R1 hold the same bytes; 0 when they
; do not, or when that cannot be found out. Not opened through a link, and not
; while something may still be writing to it.
Function SameBytes
  StrCpy $R2 0
  System::Call 'kernel32::CreateFileW(w "$PLUGINSDIR\rollback\$R3", i 0x80000000, i 5, p 0, i 3, i 0x200000, p 0) p .r3'
  System::Call 'kernel32::CreateFileW(w R1, i 0x80000000, i 5, p 0, i 3, i 0x200000, p 0) p .r4'
  System::Alloc 1048576
  Pop $7
  System::Alloc 1048576
  Pop $8
  ${If} $3 <> -1
  ${AndIf} $4 <> -1
  ${AndIf} $7 <> 0
  ${AndIf} $8 <> 0
    same_next:
      System::Call 'kernel32::ReadFile(p r3, p r7, i 1048576, *i .r5, p 0) i .r0'
      StrCmp $0 0 same_done
      System::Call 'kernel32::ReadFile(p r4, p r8, i 1048576, *i .r6, p 0) i .r0'
      StrCmp $0 0 same_done
      StrCmp $5 $6 0 same_done
      ${If} $5 = 0
        StrCpy $R2 1     ; both at the end, and nothing differed
        Goto same_done
      ${EndIf}
      System::Call 'ntdll::RtlCompareMemory(p r7, p r8, i r5) i .r0'
      StrCmp $0 $5 same_next same_done
  ${EndIf}
  same_done:
  System::Free $7
  System::Free $8
  ${If} $3 <> -1
    System::Call 'kernel32::CloseHandle(p r3)'
  ${EndIf}
  ${If} $4 <> -1
    System::Call 'kernel32::CloseHandle(p r4)'
  ${EndIf}
FunctionEnd

Function RestoreOne
  IntOp $ListPos $ListPos + 1
  Call LookAgain
  StrCmp $R2 "bad" restore_bad
  ${IfNot} ${FileExists} "$PLUGINSDIR\rollback\$R3"
    ; It was there before this setup, and its copy is gone: what is there now may
    ; be the only one left. Leave it, and do not call it put back.
    IntPtrOp $1 $WasThere + $ListPos
    System::Call '*$1(&i1 .r1)'
    StrCmp $1 0 0 restore_bad
    ; Not there before this setup, so it is this setup's.
    StrCmp $R2 "none" restore_done
    StrCmp $R2 "dir" restore_done
    ClearErrors
    Delete $R1
    IfErrors restore_bad restore_done
  ${EndIf}
  System::Call 'kernel32::CopyFileW(w "$PLUGINSDIR\rollback\$R3", w R1, i 0) i .r0'
  ${If} $0 <> 0
    Goto restore_done
  ${EndIf}
  ; Usually the very file whose lock made the setup fail, and so never written.
  ; Only its content can show that, not its size and date.
  Call SameBytes
  StrCmp $R2 1 restore_done
  restore_bad:
  IntOp $RestoreLeft $RestoreLeft + 1
  restore_done:
FunctionEnd

; The registration: every value this setup writes, except the shortcut choice.
!macro EachRegValue DO
  !insertmacro ${DO} Str   A_InstallDir      "${UPDATEKEY}" "InstallDir"
  !insertmacro ${DO} Str   A_Version         "${UPDATEKEY}" "Version"
  !insertmacro ${DO} Str   U_DisplayName     "${REGKEY}" "DisplayName"
  !insertmacro ${DO} Str   U_DisplayVersion  "${REGKEY}" "DisplayVersion"
  !insertmacro ${DO} Str   U_Publisher       "${REGKEY}" "Publisher"
  !insertmacro ${DO} Str   U_DisplayIcon     "${REGKEY}" "DisplayIcon"
  !insertmacro ${DO} Str   U_Location        "${REGKEY}" "InstallLocation"
  !insertmacro ${DO} Str   U_Uninstall       "${REGKEY}" "UninstallString"
  !insertmacro ${DO} Str   U_Quiet           "${REGKEY}" "QuietUninstallString"
  !insertmacro ${DO} DWORD U_NoModify        "${REGKEY}" "NoModify"
  !insertmacro ${DO} DWORD U_NoRepair        "${REGKEY}" "NoRepair"
  !insertmacro ${DO} DWORD U_Size            "${REGKEY}" "EstimatedSize"
!macroend
!macro RegDeclare KIND VAR KEY NAME
  Var Old${VAR}
  Var Had${VAR}
!macroend
!macro RegSave KIND VAR KEY NAME
  ClearErrors
  ReadReg${KIND} $Old${VAR} HKCU "${KEY}" "${NAME}"
  StrCpy $Had${VAR} 1
  IfErrors 0 +2
    StrCpy $Had${VAR} 0
!macroend
!macro RegRestore KIND VAR KEY NAME
  ClearErrors
  ReadReg${KIND} $0 HKCU "${KEY}" "${NAME}"
  StrCpy $1 1
  IfErrors 0 +2
    StrCpy $1 0
  ${If} "$Had${VAR}|$Old${VAR}" != "$1|$0"
    ClearErrors
    ${If} $Had${VAR} = 1
      WriteReg${KIND} HKCU "${KEY}" "${NAME}" $Old${VAR}
    ${Else}
      DeleteRegValue HKCU "${KEY}" "${NAME}"
    ${EndIf}
    ${If} ${Errors}
      IntOp $RestoreLeft $RestoreLeft + 1
    ${EndIf}
  ${EndIf}
!macroend
!insertmacro EachRegValue RegDeclare

Function KeepPrevious
  StrCpy $SaveFailed 0
  StrCpy $ListPos -1
  System::Alloc ${WASTHERE_SIZE}   ; all zero
  Pop $WasThere
  StrCmp $WasThere 0 0 +2
    StrCpy $SaveFailed 1
  InitPluginsDir
  ClearErrors
  CreateDirectory "$PLUGINSDIR\rollback"
  !define EACHDIR  SaveDir
  !include "program-dirs.nsh"
  !undef EACHDIR
  IfErrors 0 +2
    StrCpy $SaveFailed 1
  !define EACHFILE SaveFile
  !include "program-files.nsh"
  !include "obsolete-files.nsh"
  !insertmacro ${EACHFILE} "${OWNERMARK}"
  !insertmacro ${EACHFILE} "Uninstall.exe"
  !undef EACHFILE
  !insertmacro EachRegValue RegSave
FunctionEnd

Function PutBackPrevious
  ; Step out of the program folder: as this process's current directory it
  ; could not be removed, and the restore must not depend on it.
  SetOutPath "$TEMP"
  StrCpy $R4 0
  ; Usually something held a program file open (an antivirus scan, say), and
  ; often it lets go a moment later. So try a few times before giving up.
  putback_try:
    StrCpy $RestoreLeft 0
    StrCpy $ListPos -1               ; the same lists in the same order as KeepPrevious
    ; The look before the setup began is old by now: with pages on screen this
    ; runs only when the user closes the window. So look again, before every try,
    ; and touch no file at all if any path is not safe.
    Call CheckProgramPaths
    ${If} $BadPath == ""
      !define EACHFILE RestoreFile
      !include "program-files.nsh"
      !include "obsolete-files.nsh"
      !insertmacro ${EACHFILE} "${OWNERMARK}"
      !insertmacro ${EACHFILE} "Uninstall.exe"
      !undef EACHFILE
    ${Else}
      StrCpy $RestoreLeft 1
    ${EndIf}
    !insertmacro EachRegValue RegRestore
    StrCmp $RestoreLeft 0 putback_dirs
    IntOp $R4 $R4 + 1
    IntCmp $R4 5 putback_dirs
    Sleep 1000
    Goto putback_try
  putback_dirs:
  ; Once more: the answer also decides what .onInstFailed says and starts.
  Call CheckProgramPaths
  ${If} $BadPath == ""
    !define EACHDIR RestoreDir
    !include "program-dirs.nsh"
    !undef EACHDIR
  ${ElseIf} $RestoreLeft = 0
    StrCpy $RestoreLeft 1
  ${EndIf}
  ${If} $HadInstall = 0
    DeleteRegKey /ifempty HKCU "${REGKEY}"
    DeleteRegKey /ifempty HKCU "${UPDATEKEY}"
    ${If} $FolderWasThere = 0
    ${AndIf} $BadPath == ""
      RMDir "$INSTDIR"
    ${EndIf}
  ${EndIf}
FunctionEnd

Function .onInit
  StrCpy $UpdateMode 0
  StrCpy $FilesTouched 0
  StrCpy $HadInstall 0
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
    StrCpy $R1 "$INSTDIR\${EXENAME}"
    Call LookAt
    StrCmp $R2 "file" 0 init_check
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
  !insertmacro CheckNotRunningBody ""
  Call InitDesktopChoice
FunctionEnd

; Runs after ANY abort in the install section; with pages on screen, when the
; user closes the window that says the setup did not finish. Only if files were
; being written is there anything to put back; an abort before that (folder
; refused, no rollback copy) keeps its own exit code. In update mode SAV is then
; started again, unless the version that was there is not completely back.
Function .onInstFailed
  ${If} $FilesTouched = 1
    Call PutBackPrevious
    SetErrorLevel 5
    ${If} $UpdateMode = 1
      ${If} $RestoreLeft = 0
        WriteRegStr HKCU "${UPDATEKEY}" "UpdateResult" "restored"
      ${Else}
        WriteRegStr HKCU "${UPDATEKEY}" "UpdateResult" "restore-failed"
      ${EndIf}
    ${EndIf}
    ${If} $BadPath != ""
      ${If} $HadInstall = 1
        StrCpy $R6 "${APPNAME} was not upgraded, and the version you had before is NOT completely back in place. It may not start."
      ${Else}
        StrCpy $R6 "${APPNAME} was not installed, and some of its files are still there."
      ${EndIf}
      StrCpy $R6 "$R6$\n$\n$BadWhy:$\n$BadPath$\n$\nRemove the link, or allow access. Then run this setup file again, before you start SAV:$\n$EXEPATH$\n$\nYour SAV data was not changed."
    ${ElseIf} $HadInstall = 1
      ${If} $RestoreLeft = 0
        StrCpy $R6 "${APPNAME} was not upgraded. The version you had before is back in place.$\n$\nYour SAV data was not changed."
      ${Else}
        ; After an update from inside SAV the user has never seen where this file is.
        StrCpy $R6 "${APPNAME} was not upgraded, and $RestoreLeft item(s) of the version you had before could not be put back. It is not complete now, so it was not started.$\n$\nTo repair it, close other programs and run this setup file again, before you start SAV:$\n$EXEPATH$\n$\nYour SAV data was not changed."
      ${EndIf}
    ${ElseIf} $RestoreLeft = 0
      StrCpy $R6 "${APPNAME} was not installed. Nothing was left behind."
    ${Else}
      StrCpy $R6 "${APPNAME} was not installed, and $RestoreLeft file(s) could not be removed again from:$\n$INSTDIR"
    ${EndIf}
    ${IfNot} ${Silent}
      MessageBox MB_OK|MB_ICONEXCLAMATION "$R6"
    ${ElseIf} $UpdateMode = 1
    ${AndIf} $RestoreLeft <> 0
      ; An update is silent, but its user is waiting for SAV, which is not started
      ; below in this case. This is the only box a silent run ever shows, and there
      ; is no other window, so it comes to the front.
      MessageBox MB_OK|MB_ICONEXCLAMATION|MB_SETFOREGROUND|MB_TOPMOST "$R6"
    ${EndIf}
  ${EndIf}
  ${If} $UpdateMode = 1
    ; Start only what is known to be complete: nothing was written, or everything is
    ; back. An unsafe path counts as not back ($RestoreLeft is then never 0).
    ${If} $FilesTouched = 0
    ${OrIf} $RestoreLeft = 0
      !insertmacro RelaunchSav
    ${EndIf}
  ${EndIf}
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
  !insertmacro CheckNotRunningBody "un."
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

; 1: a file of SAV's could not be deleted and is still there.
Var OwnedLeft
; Deletes one name. NSIS sets the error
; flag when a file is there and stays there, not when there is none.
!macro DeleteOwned NAME
  ClearErrors
  Delete "${DATADIR}\${NAME}"
  IfErrors 0 +2
    StrCpy $OwnedLeft 1
!macroend

; $R7 = 1 when $R5 consists only of characters in $R6 (an empty text does).
Function un.OnlyChars
  StrCpy $R7 1
  StrCpy $6 0
  only_next:
    StrCpy $7 $R5 1 $6
    StrCmp $7 "" only_done
    IntOp $6 $6 + 1
    StrCpy $8 0
    only_look:
      StrCpy $9 $R6 1 $8
      StrCmp $9 "" only_no
      IntOp $8 $8 + 1
      StrCmp $9 $7 only_next only_look
  only_no:
    StrCpy $R7 0
  only_done:
FunctionEnd

; Deletes the files named $R3<date>-<time>$R4, with the counter SAV adds when that
; name is taken (-2, or 32 hex digits) and the files SQLite puts beside them. A
; wildcard would not do: "????????-??????" also fits "personal-backup".
Function un.DeleteDated
  StrLen $2 $R3
  FindFirst $3 $4 "${DATADIR}\$R3*"
  dated_look:
    StrCmp $4 "" dated_done
    StrCpy $5 $4 $2
    StrCmp $5 $R3 0 dated_next     ; the search also answers for short names
    StrCpy $5 $4 "" $2
    StrCpy $R6 "0123456789"
    StrCpy $R5 $5 8
    StrCpy $0 $5 1 8
    StrCpy $1 $5 6 9
    StrCmp $0 "-" 0 dated_next
    StrCpy $R5 "$R5$1"
    StrLen $0 $R5
    StrCmp $0 14 0 dated_next
    Call un.OnlyChars
    StrCmp $R7 1 0 dated_next
    StrCpy $5 $5 "" 15
    StrLen $1 $R4
    StrCpy $0 $5 $1
    StrCmp $0 $R4 0 dated_next
    StrCpy $5 $5 "" $1
    StrCpy $0 $5 "" -4
    StrCmp $0 "-wal" 0 +2
      StrCpy $5 $5 -4
    StrCmp $0 "-shm" 0 +2
      StrCpy $5 $5 -4
    StrCpy $0 $5 "" -8
    StrCmp $0 "-journal" 0 +2
      StrCpy $5 $5 -8
    StrCmp $5 "" dated_delete
    StrCpy $0 $5 1
    StrCmp $0 "-" 0 dated_next
    StrCpy $R5 $5 "" 1
    StrCmp $R5 "" dated_next
    StrCpy $R6 "0123456789abcdef"
    Call un.OnlyChars
    StrCmp $R7 1 0 dated_next
  dated_delete:
    ClearErrors
    Delete "${DATADIR}\$4"
    IfErrors 0 +2
      StrCpy $OwnedLeft 1
  dated_next:
    FindNext $3 $4
    Goto dated_look
  dated_done:
  FindClose $3
FunctionEnd
!macro DeleteDated PREFIX SUFFIX
  StrCpy $R3 "${PREFIX}"
  StrCpy $R4 "${SUFFIX}"
  Call un.DeleteDated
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

; Deletes the files SAV creates, by name, then each folder only if that left
; it empty. Never RMDir /r: a file the user put there stays, and so does the
; folder around it. $DataResult says what happened, for the closing message.
Function un.DeleteSavData
  StrCpy $OwnedLeft 0
  !insertmacro SavIsRunning
  ${If} $R8 = 1
    StrCpy $DataResult "running"
    Return
  ${EndIf}
  StrCpy $R1 "${DATADIR}"
  Call un.LookAt
  ${If} $R2 == "none"
    StrCpy $DataResult "none"
    Return
  ${ElseIf} $R2 != "dir"
    ; Nothing is ever deleted through a link, or where Windows gives no answer.
    StrCpy $DataResult "link"
    Return
  ${EndIf}

  ; The database first. If it is in use it stays, and so must every backup.
  ClearErrors
  Delete "${DATADIR}\accounts.db"
  IfErrors 0 +3
    StrCpy $DataResult "locked"
    Return
  !define BASE accounts
  !include "data-files.nsh"
  !undef BASE
  !insertmacro DeleteOwned "demo.db"
  !define BASE demo
  !include "data-files.nsh"
  !undef BASE
  ; Made before "start again on this machine"; one name for both databases.
  !insertmacro DeleteDated "accounts.before-rekey-" ".db"
  !insertmacro DeleteDated "accounts.before-rekey-" ".db.tmp"
  !insertmacro DeleteOwned "errors.log"
  !insertmacro DeleteOwned "errors.log.1"
  ; Left by the 0.3 to 0.5 previews; nothing reads them now.
  !insertmacro DeleteOwned "catalog.json"
  !insertmacro DeleteOwned "catalog.json.bak"
  !insertmacro DeleteOwned "catalog.json.lock"
  !insertmacro DeleteOwned "appearance.txt"
  !insertmacro DeleteOwned "appearance.txt.lock"

  StrCpy $R1 "${DATADIR}\updates"
  Call un.LookAt
  ${If} $R2 == "dir"
    !insertmacro DeleteOwned "updates\update-state.json"
    !insertmacro DeleteOwned "updates\update-state.json.tmp"
    !insertmacro DeleteOwned "updates\pending-update.json"
    !insertmacro DeleteOwned "updates\pending-update.json.tmp"
    !insertmacro DeleteOwned "updates\SAV_v*_Setup.exe"
    !insertmacro DeleteOwned "updates\SAV_v*_Setup.exe.partial"
    !insertmacro DeleteOwned "updates\SAV_v*_Portable_win-x64.zip"
    !insertmacro DeleteOwned "updates\SAV_v*_Portable_win-x64.zip.partial"
    ClearErrors
    FindFirst $1 $2 "${DATADIR}\updates\*.*"
    IfErrors 0 +2
      StrCpy $OwnedLeft 1      ; it cannot even be listed
    FindClose $1
    RMDir "${DATADIR}\updates"
  ${ElseIf} $R2 != "none"
    StrCpy $OwnedLeft 1
  ${EndIf}

  ; "Deleted" is said only when the folder itself is gone. A folder that will
  ; not be listed looks empty, so what is left in it is never guessed.
  RMDir "${DATADIR}"
  StrCpy $R1 "${DATADIR}"
  Call un.LookAt
  ${If} $R2 == "none"
    StrCpy $DataResult "deleted"
    Return
  ${EndIf}
  ClearErrors
  FindFirst $1 $2 "${DATADIR}\*.*"
  IfErrors 0 +2
    StrCpy $OwnedLeft 1
  FindClose $1
  ${If} $OwnedLeft = 1
    StrCpy $DataResult "partial"
  ${Else}
    StrCpy $DataResult "left"
  ${EndIf}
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

  ; Before anything is copied, written or deleted: none of it through a link.
  Call CheckProgramPaths
  StrCmp $BadPath "" pathsok
    SetErrorLevel 2
    DetailPrint "Nothing was changed. $BadWhy: $BadPath"
    IfSilent +2
      MessageBox MB_OK|MB_ICONEXCLAMATION "${APPNAME} was not installed, and nothing was changed.$\n$\n$BadWhy:$\n$BadPath"
    Abort
  pathsok:

  StrCpy $FolderWasThere 0
  StrCpy $R1 $INSTDIR
  Call LookAt
  StrCmp $R2 "dir" 0 +2
    StrCpy $FolderWasThere 1
  ; The same two signs the folder check above accepts. Without either the folder
  ; is new or empty, so whatever is in it after a failure is this setup's.
  ${If} ${FileExists} "$INSTDIR\${OWNERMARK}"
  ${OrIf} ${FileExists} "$INSTDIR\${EXENAME}"
    StrCpy $HadInstall 1
    DetailPrint "Keeping a copy of the current version until the new one is in place."
  ${EndIf}
  Call KeepPrevious
  ${If} $SaveFailed = 1
    SetErrorLevel 4
    DetailPrint "Could not keep a copy of the current program files; nothing was changed."
    IfSilent +2
      MessageBox MB_OK|MB_ICONEXCLAMATION "${APPNAME} was not installed, and nothing was changed.$\n$\nThe setup first keeps a copy of the version you have now, and could not make it. Check that the disk is not full, then try again."
    Abort
  ${EndIf}

  ${If} $UpdateMode = 1
    WriteRegStr HKCU "${UPDATEKEY}" "UpdateResult" "started:${VERSION}"
  ${EndIf}
  StrCpy $FilesTouched 1

  SetOutPath "$INSTDIR"
  SetOverwrite on

  ; The whole self-contained publish, including the runtime subfolders. A file
  ; that cannot be written aborts here, or when the user presses Cancel.
  File /r "${SOURCE}\*.*"

  ; What earlier versions installed and this one does not. After the new files,
  ; so a failed copy never reaches it.
  !define EACHFILE DropFile
  !include "obsolete-files.nsh"
  !undef EACHFILE

  ; Marks this directory as one the installer created. The uninstaller refuses
  ; to delete anything without it, so it can never run over a folder it did not
  ; make -- not through a stale InstallDir registry value, not through a
  ; hand-edited UninstallString, not through a copied Uninstall.exe.
  ; Unlike File, none of the following stops by itself when it fails.
  ClearErrors
  FileOpen $0 "$INSTDIR\${OWNERMARK}" w
  FileWrite $0 "${APPNAME} ${VERSION}$\r$\n"
  FileWrite $0 "Created by the installer. The uninstaller will not clean up without this file.$\r$\n"
  FileClose $0
  IfErrors main_failed
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  IfErrors main_failed
  ${GetSize} "$INSTDIR" "/S=0K" $R0 $1 $2

  ; The registration, after every file. Appears in Settings > Apps, under the
  ; current user only.
  ClearErrors
  WriteRegStr HKCU "${UPDATEKEY}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UPDATEKEY}" "Version"    "${VERSION}"
  WriteRegStr   HKCU "${REGKEY}" "DisplayName"     "${APPNAME}"
  WriteRegStr   HKCU "${REGKEY}" "DisplayVersion"  "${VERSION}"
  WriteRegStr   HKCU "${REGKEY}" "Publisher"       "${PUBLISHER}"
  WriteRegStr   HKCU "${REGKEY}" "DisplayIcon"     "$INSTDIR\${EXENAME}"
  WriteRegStr   HKCU "${REGKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr   HKCU "${REGKEY}" "UninstallString" "$\"$INSTDIR\Uninstall.exe$\""
  WriteRegStr   HKCU "${REGKEY}" "QuietUninstallString" "$\"$INSTDIR\Uninstall.exe$\" /S"
  WriteRegDWORD HKCU "${REGKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${REGKEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${REGKEY}" "EstimatedSize" "$R0"
  IfErrors 0 main_complete
  main_failed:
    DetailPrint "The setup could not be completed."
    Abort
  main_complete:
  StrCpy $FilesTouched 2

  ; From here on nothing undoes the setup: a shortcut that cannot be written is
  ; no reason to take the new version away again.
  SetOutPath "$INSTDIR"
  CreateDirectory "$SMPROGRAMS\${APPNAME}"
  CreateShortCut  "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk" "$INSTDIR\${EXENAME}" "" "$INSTDIR\${EXENAME}" 0
  CreateShortCut  "$SMPROGRAMS\${APPNAME}\Uninstall ${APPNAME}.lnk" "$INSTDIR\Uninstall.exe"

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

Section "Uninstall"
  ; Refuse outright to touch a directory this installer did not create. Without
  ; this gate every pattern below would run inside whatever folder $INSTDIR
  ; happens to name, and $INSTDIR comes from the registry or the command line.
  IfFileExists "$INSTDIR\${OWNERMARK}" 0 notours
  ; Everything is looked at before the first delete, so a refusal leaves SAV
  ; whole. Through a linked folder the names below would be somebody else's.
  Call un.CheckProgramPaths
  StrCmp $BadPath "" 0 unsafe

  ; Remove only what the installer put here. $INSTDIR is NOT deleted blindly:
  ; if the user chose an existing folder, RMDir /r would take their files too.
  ;
  ; The satellite resource folders the .NET publish creates, one per culture,
  ; must be named explicitly. The first version of this uninstaller deleted only
  ; root-level DLLs and left 157 files behind — found by actually running an
  ; uninstall and counting, not by reading the script.
  ; Every path this build installs, one Delete per file and a NON-recursive
  ; RMDir per directory, deepest first. Generated by
  ; tools/Write-ProgramLists.ps1 from the very tree the installer packs with
  ; File /r above, so the two cannot drift apart.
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
  !define EACHFILE DropFile
  !define EACHDIR  DropDir
  !include "program-files.nsh"
  !include "program-dirs.nsh"
  !undef EACHFILE
  !undef EACHDIR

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
      StrCpy $R6 "Your SAV data was deleted. This folder still holds other files, which SAV did not create, so they were left alone:$\n${DATADIR}$\n$\nYour Steam accounts are unaffected."
      ${Break}
    ${Case} "partial"
      StrCpy $R6 "NOT all of your SAV data was deleted. Some of it is in use by another program, is behind a link, or Windows did not allow it. What is left can include a copy of your account list:$\n${DATADIR}$\n$\nClose other programs and delete that folder yourself if you want it gone. Your Steam accounts are unaffected."
      ${Break}
    ${Case} "running"
      StrCpy $R6 "Your SAV data was NOT deleted, because a copy of ${APPNAME} is running. It is still at:$\n${DATADIR}"
      ${Break}
    ${Case} "locked"
      StrCpy $R6 "Your SAV data was NOT deleted, because another program is using it. It is still at:$\n${DATADIR}"
      ${Break}
    ${Case} "link"
      StrCpy $R6 "Your SAV data was NOT deleted, because its folder is a link to somewhere else, or Windows does not allow access to it:$\n${DATADIR}"
      ${Break}
    ${Default}
      StrCpy $R6 "Your account list and backups were kept at:$\n${DATADIR}$\n$\nYour Steam accounts are unaffected."
  ${EndSwitch}
  DetailPrint "Removed. SAV data: $DataResult (${DATADIR})."
  IfSilent +2
    MessageBox MB_OK|MB_ICONINFORMATION "${APPNAME} has been removed.$\n$\n$R6"
  Return

  unsafe:
    SetErrorLevel 2
    DetailPrint "Nothing was removed. $BadWhy: $BadPath"
    IfSilent +2
      MessageBox MB_OK|MB_ICONEXCLAMATION "${APPNAME} was NOT removed, and nothing was deleted.$\n$\n$BadWhy:$\n$BadPath$\n$\nRemove the link, or allow access, and uninstall again."
    Return

  notours:
    ; Non-zero error level so a scripted uninstall can tell this apart from
    ; success instead of reporting a clean removal that never happened.
    SetErrorLevel 2
    DetailPrint "Refusing to clean $INSTDIR: no ${OWNERMARK}, so this installer did not create it."
    IfSilent +2
      MessageBox MB_OK|MB_ICONEXCLAMATION "This folder was not created by the ${APPNAME} installer, so NOTHING was deleted.$\n$\nIf you are sure you want it gone, remove it by hand:$\n$INSTDIR"
SectionEnd
