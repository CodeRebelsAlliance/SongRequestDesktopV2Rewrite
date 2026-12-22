; SongRequest Desktop - per-user Windows installer
;
; Matches the app's Windows packaging contract:
;   * per-user install, no administrator rights
;   * Apps & features entry under HKCU\...\Uninstall\SongRequestDesktop
;   * Display name "SongRequest Desktop", publisher "CodeRebelsAlliance UG"
;   * uninstaller removes shortcuts, registry/autostart entries and optionally data
;   * bundled FFmpeg/FFprobe and yt-dlp live in <install>\tools
;
; Build (from the repository root):
;   makensis /DSOURCE_DIR=/path/to/publish \
;            /DOUTPUT_FILE=/path/to/SongRequest-Setup-7.3.0-win-x64.exe \
;            /DICON_FILE=/path/to/logo.ico \
;            /DAPP_VERSION=7.3.0 /DAPP_VERSION_QUAD=7.3.0.0 \
;            /DVERSION_MAJOR=7 /DVERSION_MINOR=3 \
;            /DINSTALL_DATE=20261218 /DESTIMATED_SIZE_KB=520000 \
;            packaging/windows/installer.nsi

Unicode true
SetCompressor /SOLID lzma
SetCompressorDictSize 64

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"

!ifndef APP_VERSION
  !define APP_VERSION "7.3.3"
!endif
!ifndef APP_VERSION_QUAD
  !define APP_VERSION_QUAD "7.3.3.0"
!endif
!ifndef VERSION_MAJOR
  !define VERSION_MAJOR 7
!endif
!ifndef VERSION_MINOR
  !define VERSION_MINOR 3
!endif
!ifndef INSTALL_DATE
  !define INSTALL_DATE "20261222"
!endif
!ifndef ESTIMATED_SIZE_KB
  !define ESTIMATED_SIZE_KB 0
!endif
!ifndef SOURCE_DIR
  !define SOURCE_DIR "publish-win-x64"
!endif
!ifndef OUTPUT_FILE
  !define OUTPUT_FILE "SongRequest-Setup-${APP_VERSION}-win-x64.exe"
!endif
!ifndef ICON_FILE
  !define ICON_FILE "SongRequestDesktopV2Rewrite\logo.ico"
!endif

!define PRODUCT_NAME "SongRequest Desktop"
!define PRODUCT_EXE "SongRequest V2.exe"
!define PRODUCT_PUBLISHER "CodeRebelsAlliance UG"
!define PRODUCT_DESCRIPTION "Song request queue, soundboard and playback for live events."
!define PRODUCT_URL "https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite"
!define PRODUCT_UPDATE_URL "https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/releases/latest"
!define UNINSTALL_EXE "Uninstall.exe"
!define UNINSTALL_REG_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\SongRequestDesktop"
!define AUTOSTART_RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
!define AUTOSTART_VALUE_NAME "SongRequest"

Name "${PRODUCT_NAME} ${APP_VERSION}"
Caption "${PRODUCT_NAME} ${APP_VERSION} Setup"
OutFile "${OUTPUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\SongRequest"
InstallDirRegKey HKCU "${UNINSTALL_REG_KEY}" "InstallLocation"
RequestExecutionLevel user
BrandingText "${PRODUCT_NAME} ${APP_VERSION}"
Icon "${ICON_FILE}"
UninstallIcon "${ICON_FILE}"
ShowInstDetails show
ShowUninstDetails show

VIProductVersion "${APP_VERSION_QUAD}"
VIAddVersionKey "ProductName" "${PRODUCT_NAME}"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "FileDescription" "${PRODUCT_NAME} Setup"
VIAddVersionKey "FileVersion" "${APP_VERSION}"
VIAddVersionKey "CompanyName" "${PRODUCT_PUBLISHER}"
VIAddVersionKey "LegalCopyright" "Copyright (c) ${PRODUCT_PUBLISHER}"
VIAddVersionKey "Comments" "${PRODUCT_DESCRIPTION}"

!define MUI_ABORTWARNING
!define MUI_ICON "${ICON_FILE}"
!define MUI_UNICON "${ICON_FILE}"
!define MUI_WELCOMEPAGE_TITLE "${PRODUCT_NAME} ${APP_VERSION}"
!define MUI_WELCOMEPAGE_TEXT "This wizard installs ${PRODUCT_NAME} for the current user.$\r$\n$\r$\nNo administrator rights are required. The application, bundled FFmpeg tools and yt-dlp will be placed in your user profile and registered in Windows Settings (Apps & features).$\r$\n$\r$\nClick Next to continue."
!define MUI_DIRECTORYPAGE_TEXT_TOP "Choose the folder where ${PRODUCT_NAME} should be installed. The default location is under your local AppData folder, so no administrator rights are needed. Downloaded music and the local library are stored alongside the application."
!define MUI_FINISHPAGE_RUN "$INSTDIR\${PRODUCT_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Launch ${PRODUCT_NAME}"
!define MUI_FINISHPAGE_LINK "Project website"
!define MUI_FINISHPAGE_LINK_LOCATION "${PRODUCT_URL}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

Function .onInit
  ; The app is a 64-bit process and writes the uninstall entry in the native
  ; 64-bit view; keep the installer in the same view.
  SetRegView 64
FunctionEnd

Function un.onInit
  SetRegView 64
FunctionEnd

LangString DESC_SecMain ${LANG_ENGLISH} "Install ${PRODUCT_NAME} (application, bundled FFmpeg/FFprobe, yt-dlp, Start Menu shortcut and Apps & features entry)."
LangString DESC_SecDesktop ${LANG_ENGLISH} "Create a shortcut to ${PRODUCT_NAME} on the desktop."

Section "!${PRODUCT_NAME} (required)" SecMain
  SectionIn RO
  SetShellVarContext current
  SetRegView 64

  ; Replace an existing install cleanly if the app is currently open.
  nsExec::ExecToLog 'taskkill /F /IM "${PRODUCT_EXE}"'
  Sleep 400

  SetOutPath "$INSTDIR"
  File /r "${SOURCE_DIR}/*"
  WriteUninstaller "$INSTDIR\${UNINSTALL_EXE}"

  CreateDirectory "$SMPROGRAMS"
  CreateShortcut "$SMPROGRAMS\${PRODUCT_NAME}.lnk" "$INSTDIR\${PRODUCT_EXE}" "" "$INSTDIR\${PRODUCT_EXE}" 0 SW_SHOWNORMAL "" "${PRODUCT_DESCRIPTION}"

  ; Preserve the original install date when re-installing/upgrading.
  ReadRegStr $0 HKCU "${UNINSTALL_REG_KEY}" "InstallDate"
  ${If} $0 == ""
    StrCpy $0 "${INSTALL_DATE}"
  ${EndIf}

  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "DisplayName" "${PRODUCT_NAME}"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "Publisher" "${PRODUCT_PUBLISHER}"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "Version" "${APP_VERSION}"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "Comments" "${PRODUCT_DESCRIPTION}"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "DisplayIcon" "$INSTDIR\${PRODUCT_EXE},0"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "UninstallString" '"$INSTDIR\${UNINSTALL_EXE}"'
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "QuietUninstallString" '"$INSTDIR\${UNINSTALL_EXE}" /S'
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "InstallDate" "$0"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "URLInfoAbout" "${PRODUCT_URL}"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "URLUpdateInfo" "${PRODUCT_UPDATE_URL}"
  WriteRegDWORD HKCU "${UNINSTALL_REG_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_REG_KEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINSTALL_REG_KEY}" "VersionMajor" ${VERSION_MAJOR}
  WriteRegDWORD HKCU "${UNINSTALL_REG_KEY}" "VersionMinor" ${VERSION_MINOR}
  WriteRegDWORD HKCU "${UNINSTALL_REG_KEY}" "EstimatedSize" ${ESTIMATED_SIZE_KB}
SectionEnd

Section "Desktop shortcut" SecDesktop
  SetShellVarContext current
  CreateShortcut "$DESKTOP\${PRODUCT_NAME}.lnk" "$INSTDIR\${PRODUCT_EXE}" "" "$INSTDIR\${PRODUCT_EXE}" 0 SW_SHOWNORMAL "" "${PRODUCT_DESCRIPTION}"
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} $(DESC_SecMain)
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} $(DESC_SecDesktop)
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  SetShellVarContext current
  SetRegView 64

  nsExec::ExecToLog 'taskkill /F /IM "${PRODUCT_EXE}"'
  Sleep 400

  Delete "$SMPROGRAMS\${PRODUCT_NAME}.lnk"
  Delete "$DESKTOP\${PRODUCT_NAME}.lnk"

  DeleteRegKey HKCU "${UNINSTALL_REG_KEY}"
  DeleteRegValue HKCU "${AUTOSTART_RUN_KEY}" "${AUTOSTART_VALUE_NAME}"

  ; The app generates its own uninstall.cmd in this folder when launched.
  RMDir /r "$LOCALAPPDATA\SongRequestDesktopV2Rewrite\uninstaller"

  ; In interactive mode ask whether to remove settings/saved login/models. A
  ; silent uninstall (/S) mirrors the app's quiet uninstaller and keeps personal
  ; data unless the user removes it explicitly.
  IfSilent keep_data
  MessageBox MB_YESNO|MB_ICONQUESTION "Also delete your SongRequest settings, saved login, AI models and local caches?$\r$\n$\r$\nChoose No to keep them for a future install." IDNO keep_data
  RMDir /r "$APPDATA\SongRequestDesktopV2Rewrite"
  RMDir /r "$LOCALAPPDATA\SongRequestDesktopV2Rewrite"

keep_data:
  Delete "$INSTDIR\${UNINSTALL_EXE}"
  RMDir /r "$INSTDIR"
SectionEnd
