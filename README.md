# deskfollow

모니터 한 대에 연결한 여러 컴퓨터를 오갈 때, 키보드를 옮기면 모니터 입력과 마우스가 따라오게 하는 작은 앱(MonitorSwitch)입니다. macOS와 Windows용이 있습니다.

*A small macOS/Windows app that switches a shared monitor's input over DDC/CI and sends a Logitech MX Master 3 along with it, following whichever computer your keyboard moves to.*

## 기능

- 트레이(메뉴 막대) 아이콘을 누르면 열리는 패널이나 단축키로 모니터 입력 전환. macOS와 Windows의 화면과 메뉴가 같습니다.
  - 단축키: `Ctrl+Alt(⌥)+Shift+숫자`. 설정에서 끌 수 있습니다.
- 한국어, 영어, 일본어, 중국어(간체·번체), 스페인어, 프랑스어 지원
- 포트마다 마우스 번호(Easy-Switch 1~3)를 지정해 함께 전환
- 키보드를 받은 컴퓨터가 모니터를 불러오고, 떠난 컴퓨터가 마우스를 뒤따라 보냄
- 모니터를 받을 컴퓨터의 패널에서 바꿔도, 마우스를 가진 컴퓨터가 뒤따라 보냄

## 알아둘 점

개인 책상에 맞춰 만든 앱이라 아래 기기에 맞춰져 있습니다. 다른 기기에서는 코드를 고쳐야 할 수 있습니다.

- **모니터:** DX320UHD60. HDMI 1로 전환할 때 표준과 다른 번호를 보냅니다(`writeCode`). HDMI 2·3의 번호는 아직 찾지 못했습니다.
- **마우스:** 블루투스로 직접 연결한 Logitech MX Master 3(046D:B023)
- **키보드:** macOS에서는 블루투스 이름이 `HANSUNG BT5.2 KB`인 키보드만 감지합니다. Windows에서는 어떤 키보드든 키가 눌리면 감지합니다. 어떤 키인지는 읽지 않습니다.

시험 상태:

- macOS: 모니터 전환(DP 1, HDMI 1)과 마우스 보내기를 확인했습니다. 키보드 따라가기는 아직 확인 중입니다.
- Windows: 컴파일만 확인했고 실제 동작은 아직 확인 중입니다.

## 설치

설치한 앱을 한 번 열면, 그다음부터는 로그인할 때 창 없이 트레이(메뉴 막대)에서 자동으로 실행됩니다. 설정은 새 버전을 설치해도 그대로 남습니다.

- **macOS:** 켜져 있는 이전 버전을 종료하고, `MonitorSwitch-버전.dmg`를 열어 앱을 `Applications`(응용 프로그램) 폴더로 끌어다 놓은 뒤 그 폴더에서 엽니다. 공증하지 않아 처음에는 막힐 수 있습니다. 그때는 시스템 설정 > 개인정보 보호 및 보안에서 "그래도 열기"를 누릅니다. 지울 때는 앱을 휴지통으로 옮깁니다.
- **Windows:** `MonitorSwitch-Setup-버전.exe`를 실행하고 설치를 누릅니다. 관리자 권한 없이 현재 사용자에게만 설치됩니다. 실행 중인 이전 버전은 설치할 때 종료됩니다. 서명하지 않아 "PC 보호" 창이 뜨면 추가 정보 > 실행을 누릅니다. 지울 때는 설정 > 앱에서 제거합니다.

자동 실행은 앱 설정의 "컴퓨터를 켜면 자동 실행"에서 끌 수 있습니다. 새 버전을 설치해도 꺼 둔 상태가 유지됩니다.

## 빌드

**macOS** (Apple Silicon, macOS 14 이상, Xcode 명령줄 도구)

```bash
mac/build.sh
```

`mac/MonitorSwitch.app`이 만들어집니다. 마우스를 보내려면 시스템 설정 > 개인정보 보호 및 보안 > 입력 모니터링에서 허용해야 합니다. Apple Development 인증서가 없으면 다시 빌드할 때마다 권한도 다시 허용해야 합니다.

설치 파일은 `mac/package.sh`로 만듭니다. 앱을 빌드한 뒤 `mac/MonitorSwitch-버전.dmg`에 담습니다.

**Windows** (Windows 10/11에서 실행, .NET SDK로 빌드)

```bash
dotnet build windows -c Release
```

설치 프로그램은 [NSIS](https://nsis.sourceforge.io)로 만듭니다. `windows/bin/MonitorSwitch-Setup-버전.exe`가 만들어집니다.

```bash
makensis windows/installer.nsi
```

## 설정

패널의 톱니바퀴나 트레이 아이콘의 오른쪽 클릭 메뉴에서 "설정…"을 엽니다. 포트의 ⋯를 누르거나 오른쪽 클릭해도 바꿀 수 있고, 포트 이름은 여기서 바꿉니다. macOS의 마우스 권한 안내도 설정에 나옵니다. 종료는 트레이 아이콘의 오른쪽 클릭 메뉴에 있습니다.

앱을 처음 열면 언어를 고릅니다. 나중에 설정의 "언어"에서 바꿀 수 있습니다. 화면 문구는 두 앱이 `strings.json`을 함께 씁니다.

1. 각 포트에 그 컴퓨터의 마우스 번호를 지정합니다.
2. "이 컴퓨터의 포트"에서 이 컴퓨터가 꽂힌 포트를 고릅니다.
3. 쓰지 않는 포트는 숨깁니다.

마우스와 키보드 따라가기 기능을 쓰려면 모든 컴퓨터에서 앱이 실행 중이어야 합니다. 모니터의 DDC/CI 설정도 켜져 있어야 합니다.

## 라이선스

[MIT](LICENSE)
