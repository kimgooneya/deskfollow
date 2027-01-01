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

LoadLanguageFile "${NSISDIR}\Contrib\Language files\Korean.nlf"
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=1042 "ProductName" "${TITLE}"
VIAddVersionKey /LANG=1042 "FileDescription" "${TITLE} 설치"
VIAddVersionKey /LANG=1042 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1042 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=1042 "LegalCopyright" "MIT License"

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
    MessageBox MB_YESNO "${TITLE}를 제거할까요?" IDYES +2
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
