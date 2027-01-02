; MonitorSwitch 설치 프로그램. 먼저 dotnet build windows -c Release 로 exe를 만든다.
Unicode true
SetCompressor /SOLID lzma
!include LogicLib.nsh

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

; 첫 줄의 언어는 지원하지 않는 언어의 시스템에서 쓴다. 문구는 strings.json과 같다.
!macro LANGUAGE FILE ID TITLE_TEXT REMOVE_TEXT
  LoadLanguageFile "${NSISDIR}\Contrib\Language files\${FILE}.nlf"
  VIAddVersionKey /LANG=${ID} "ProductName" "${TITLE}"
  VIAddVersionKey /LANG=${ID} "FileDescription" "${TITLE_TEXT}"
  VIAddVersionKey /LANG=${ID} "FileVersion" "${VERSION}"
  VIAddVersionKey /LANG=${ID} "ProductVersion" "${VERSION}"
  VIAddVersionKey /LANG=${ID} "LegalCopyright" "MIT License"
  LangString REMOVE ${ID} "${REMOVE_TEXT}"
!macroend
VIProductVersion "${VERSION}.0"
!insertmacro LANGUAGE English 1033 "Install MonitorSwitch" "Uninstall MonitorSwitch?"
!insertmacro LANGUAGE Korean 1042 "MonitorSwitch 설치" "MonitorSwitch를 제거할까요?"
!insertmacro LANGUAGE Japanese 1041 "MonitorSwitchのインストール" "MonitorSwitchを削除しますか？"
!insertmacro LANGUAGE SimpChinese 2052 "安装 MonitorSwitch" "要卸载 MonitorSwitch 吗？"
!insertmacro LANGUAGE TradChinese 1028 "安裝 MonitorSwitch" "要解除安裝 MonitorSwitch 嗎？"
!insertmacro LANGUAGE Spanish 1034 "Instalar MonitorSwitch" "¿Desinstalar MonitorSwitch?"
!insertmacro LANGUAGE French 1036 "Installer MonitorSwitch" "Désinstaller MonitorSwitch ?"

Icon "../icon/app.ico"
UninstallIcon "../icon/app.ico"

; 설치 화면은 앱이 그린다(Setup.cs). 그 화면이 이 파일을 /S로 다시 실행하면 아래 Section이 조용히 설치한다.
; 사본 이름에 Setup이 들어가야 --quit이 설치 화면까지 끄지 않는다.
!define SCREEN "$PLUGINSDIR\${APP}Setup.exe"

Function .onInit
  ${IfNot} ${Silent}
    InitPluginsDir
    File "/oname=${SCREEN}" "bin/Release/net48/${APP}.exe"
    ExecWait '"${SCREEN}" --setup "$EXEPATH"'
    SetErrorLevel 0
    Quit
  ${EndIf}
FunctionEnd

Function un.onInit
  ${IfNot} ${Silent}
    InitPluginsDir
    ; 작업 폴더가 설치 폴더면 폴더를 지울 수 없다.
    SetOutPath "$PLUGINSDIR"
    ClearErrors
    CopyFiles /SILENT "$INSTDIR\${APP}.exe" "${SCREEN}"
    ${IfNot} ${Errors}
      ExecWait '"${SCREEN}" --uninstall "$INSTDIR\uninstall.exe"'
      Quit
    ${EndIf}
    ; 앱 파일이 이미 없으면 화면을 띄울 수 없으니 기본 창으로 묻는다.
    MessageBox MB_YESNO "$(REMOVE)" IDYES +2
    Quit
    SetSilent silent
  ${EndIf}
FunctionEnd

Section
  ; 실행 중인 앱은 파일을 바꿀 수 없으니 먼저 끈다. 예전 단독 exe도 함께 꺼진다.
  InitPluginsDir
  File "/oname=$PLUGINSDIR\${APP}.exe" "bin/Release/net48/${APP}.exe"
  ExecWait '"$PLUGINSDIR\${APP}.exe" --quit'

  ; 조용히 설치할 때는 파일을 쓰지 못해도 그냥 넘어가므로 직접 확인해 설치 화면에 알린다.
  ClearErrors
  SetOutPath "$INSTDIR"
  File "bin/Release/net48/${APP}.exe"
  ${If} ${Errors}
    SetErrorLevel 2
    Quit
  ${EndIf}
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
