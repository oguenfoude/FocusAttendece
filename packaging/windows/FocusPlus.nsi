; FocusPlus per-user Windows installer (NSIS 3.x, Unicode).
;
; Build (from the repository root):
;   makensis -DVERSION=1.0.0 \
;            -DSRCDIR=<published win-x64 dir> \
;            -DOUTFILE=<output .exe> \
;            -DICONFILE=<focusplus.ico> \
;            packaging/windows/FocusPlus.nsi
;
; Installs into %LOCALAPPDATA%\Programs\FocusPlus for the current user only,
; creates Start Menu and Desktop shortcuts, registers an uninstaller in
; Add/Remove Programs and installs the VC++ x64 runtime when it is missing and
; VC_redist.x64.exe is present in the payload.

!include "MUI2.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"

!ifndef VERSION
  !define VERSION "1.1.0"
!endif
!ifndef SRCDIR
  !error "SRCDIR is required (published win-x64 directory)"
!endif
!ifndef OUTFILE
  !define OUTFILE "FocusPlus-windows-x64-setup.exe"
!endif
!ifdef ICONFILE
  !define MUI_ICON "${ICONFILE}"
  !define MUI_UNICON "${ICONFILE}"
!endif

!define APPNAME "FocusPlus"
!define COMPANY "OPGI M'Sila"
!define APPEXE "FocusPlus.exe"
!define REGKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\FocusPlus"
!define APPKEY "Software\FocusPlus"

Name "${APPNAME} ${VERSION}"
Caption "${APPNAME} ${VERSION} Setup"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\FocusPlus"
InstallDirRegKey HKCU "${APPKEY}" "InstallDir"
RequestExecutionLevel user
Unicode true
SetCompressor /SOLID lzma
SetCompressorDictSize 32
CRCCheck on

VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=1033 "ProductName"     "${APPNAME}"
VIAddVersionKey /LANG=1033 "ProductVersion"  "${VERSION}"
VIAddVersionKey /LANG=1033 "FileVersion"     "${VERSION}.0"
VIAddVersionKey /LANG=1033 "FileDescription" "${APPNAME} Setup"
VIAddVersionKey /LANG=1033 "CompanyName"     "${COMPANY}"
VIAddVersionKey /LANG=1033 "LegalCopyright"  "Copyright ${COMPANY}"

!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "${APPNAME} ${VERSION}"
!define MUI_WELCOMEPAGE_TEXT "This wizard will install ${APPNAME} ${VERSION} for the current user.$\r$\n$\r$\nNo administrator rights are required; files go to your profile and can be removed from Settings > Apps."
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APPEXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Launch ${APPNAME}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "French"

Section "FocusPlus" SecInstall
  SetShellVarContext current
  SetOutPath "$INSTDIR"
  File /r "${SRCDIR}/*.*"

  ; --- Visual C++ x64 runtime check -------------------------------------
  ; The x64 app needs the 64-bit msvcp140.dll. Disable WOW64 redirection so a
  ; 32-bit NSIS process does not mistake SysWOW64's copy for the 64-bit one.
  StrCpy $1 "0"
  ${If} ${RunningX64}
    ${DisableX64FSRedirection}
    StrCpy $1 "1"
  ${EndIf}

  IfFileExists "$WINDIR\System32\msvcp140.dll" focus_vc_present
  IfFileExists "$INSTDIR\VC_redist.x64.exe" 0 focus_vc_absent
    DetailPrint "Microsoft Visual C++ runtime missing; installing VC_redist.x64.exe..."
    ExecWait '"$INSTDIR\VC_redist.x64.exe" /install /quiet /norestart' $0
    DetailPrint "VC_redist.x64.exe exit code: $0"
    Goto focus_vc_done
  focus_vc_absent:
    DetailPrint "Microsoft Visual C++ runtime (msvcp140.dll) is missing and VC_redist.x64.exe was not bundled."
    MessageBox MB_ICONEXCLAMATION "Microsoft Visual C++ 2015-2022 x64 runtime was not found on this system and was not bundled with this installer.$\r$\n$\r$\nIf ${APPNAME} does not start, install it from https://aka.ms/vs/17/release/vc_redist.x64.exe and run ${APPNAME} again."
    Goto focus_vc_done
  focus_vc_present:
    DetailPrint "Microsoft Visual C++ runtime detected."
  focus_vc_done:

  ${If} $1 == "1"
    ${EnableX64FSRedirection}
  ${EndIf}
  ; ----------------------------------------------------------------------

  CreateDirectory "$SMPROGRAMS\${APPNAME}"
  CreateShortcut "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk" "$INSTDIR\${APPEXE}" "" "$INSTDIR\${APPEXE}" 0
  CreateShortcut "$SMPROGRAMS\${APPNAME}\Uninstall ${APPNAME}.lnk" "$INSTDIR\Uninstall.exe" "" "$INSTDIR\Uninstall.exe" 0
  CreateShortcut "$DESKTOP\${APPNAME}.lnk" "$INSTDIR\${APPEXE}" "" "$INSTDIR\${APPEXE}" 0

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ${GetSize} "$INSTDIR" "/S=0K" $2 $3 $4
  WriteRegStr   HKCU "${REGKEY}" "DisplayName"     "${APPNAME}"
  WriteRegStr   HKCU "${REGKEY}" "DisplayVersion"  "${VERSION}"
  WriteRegStr   HKCU "${REGKEY}" "Publisher"       "${COMPANY}"
  WriteRegStr   HKCU "${REGKEY}" "DisplayIcon"     "$INSTDIR\${APPEXE},0"
  WriteRegStr   HKCU "${REGKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr   HKCU "${REGKEY}" "URLInfoAbout"    "https://github.com/oguenfoude/FocusAttendece"
  WriteRegStr   HKCU "${REGKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr   HKCU "${REGKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${REGKEY}" "NoModify"        1
  WriteRegDWORD HKCU "${REGKEY}" "NoRepair"        1
  WriteRegDWORD HKCU "${REGKEY}" "EstimatedSize"   $2
  WriteRegStr   HKCU "${APPKEY}" "InstallDir"      "$INSTDIR"
  WriteRegStr   HKCU "${APPKEY}" "Version"         "${VERSION}"
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  Delete "$DESKTOP\${APPNAME}.lnk"
  Delete "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk"
  Delete "$SMPROGRAMS\${APPNAME}\Uninstall ${APPNAME}.lnk"
  RMDir "$SMPROGRAMS\${APPNAME}"

  DeleteRegKey HKCU "${REGKEY}"
  DeleteRegKey HKCU "${APPKEY}"

  ; User data lives in %LOCALAPPDATA%\FocusPlus and is intentionally kept.
  Delete "$INSTDIR\Uninstall.exe"
  RMDir /r "$INSTDIR"
SectionEnd
