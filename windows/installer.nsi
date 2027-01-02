; MonitorSwitch 설치 프로그램. 먼저 dotnet build windows -c Release 로 exe를 만든다.
Unicode true
SetCompressor /SOLID lzma
!include MUI2.nsh

!define APP MonitorSwitch
!define TITLE "MonitorSwitch"
!searchparse /file "../VERSION" "" VERSION
!define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
!define APPROVED_KEY "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP}"

Name "${TITLE}"
OutFile "bin/${APP}-Setup-${VERSION}.exe"
; 현재 사용자에게만 설치하므로 관리자 권한이 필요 없다.
RequestExecutionLevel user
InstallDir "$LOCALAPPDATA\Programs\${APP}"
ManifestDPIAware true

VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=1042 "ProductName" "${TITLE}"
VIAddVersionKey /LANG=1042 "FileDescription" "${TITLE} 설치"
VIAddVersionKey /LANG=1042 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1042 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=1042 "LegalCopyright" "MIT License"

!define MUI_ICON "../icon/app.ico"
!define MUI_UNICON "../icon/app.ico"
!define MUI_WELCOMEPAGE_TEXT "MonitorSwitch ${VERSION}을 설치합니다.$\r$\n$\r$\n설치가 끝나면 컴퓨터를 켜고 로그인할 때마다 트레이에서 자동으로 실행됩니다. 트레이 메뉴의 $\"컴퓨터를 켜면 자동 실행$\"에서 끌 수 있습니다.$\r$\n$\r$\n실행 중인 이전 버전은 종료되고, 설정은 그대로 남습니다."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP}.exe"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Korean"

Section
  ; 실행 중인 앱은 파일을 바꿀 수 없으니 먼저 끈다. 예전 단독 exe도 함께 꺼진다.
  InitPluginsDir
  File "/oname=$PLUGINSDIR\${APP}.exe" "bin/Release/net48/${APP}.exe"
  ExecWait '"$PLUGINSDIR\${APP}.exe" --quit'

  SetOutPath "$INSTDIR"
  File "bin/Release/net48/${APP}.exe"
  WriteUninstaller "$INSTDIR\uninstall.exe"
  CreateShortcut "$SMPROGRAMS\${TITLE}.lnk" "$INSTDIR\${APP}.exe"

  ; 처음 설치할 때만 자동 실행을 켠다. 새 버전으로 덮어쓸 때는 사용자가 꺼 둔 것을 되돌리지 않는다.
  ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "UninstallString"
  ${If} $0 == ""
    WriteRegStr HKCU "${RUN_KEY}" "${APP}" '"$INSTDIR\${APP}.exe" --background'
    DeleteRegValue HKCU "${APPROVED_KEY}" "${APP}"
  ${EndIf}

  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${TITLE}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${APP}.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
SectionEnd

; 포트와 마우스 설정(HKCU\Software\MonitorSwitch)은 다시 설치할 때 쓰도록 남긴다.
Section Uninstall
  ExecWait '"$INSTDIR\${APP}.exe" --quit'
  Delete "$INSTDIR\${APP}.exe"
  Delete "$INSTDIR\uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${TITLE}.lnk"
  DeleteRegValue HKCU "${RUN_KEY}" "${APP}"
  DeleteRegValue HKCU "${APPROVED_KEY}" "${APP}"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
SectionEnd
