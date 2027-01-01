#!/bin/bash
# 클라우드(Ubuntu)에서 Windows 설치 파일을 만들고 검사한다. 사용법: build-windows.sh <소스 폴더>
# 마지막 줄에 "파일 경로, 크기, sha256"을 쓴다.
set -euo pipefail
cd "${1:?소스 폴더를 지정하세요}"
version=$(tr -d '[:space:]' < VERSION)
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "VERSION이 1.2.3 형식이 아닙니다: $version" >&2; exit 1; }

packages=()
command -v dotnet >/dev/null || packages+=(dotnet-sdk-8.0)
command -v makensis >/dev/null || packages+=(nsis)
if ((${#packages[@]})); then
  sudo=; ((EUID == 0)) || sudo=sudo
  $sudo apt-get update -qq
  $sudo env DEBIAN_FRONTEND=noninteractive apt-get install -y -qq "${packages[@]}" >/dev/null
fi

# 이전 결과가 남아 있으면 빌드가 실패해도 성공으로 보일 수 있다.
rm -rf windows/bin windows/obj
dotnet build windows -c Release --nologo
makensis -V2 windows/installer.nsi

file=$PWD/windows/bin/MonitorSwitch-Setup-$version.exe
[[ -s $file && $(head -c2 "$file") == MZ ]] || { echo "설치 파일이 만들어지지 않았습니다: $file" >&2; exit 1; }
echo "$file $(stat -c %s "$file") $(sha256sum "$file" | cut -d' ' -f1)"
