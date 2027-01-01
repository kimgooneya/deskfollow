#!/bin/zsh
# 앱을 빌드해 설치용 dmg(MonitorSwitch-버전.dmg)로 묶는다. 열어서 앱을 응용 프로그램 폴더로 끌어다 놓는다.
set -e
cd "${0:A:h}"
./build.sh
version=$(<../VERSION)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
ditto MonitorSwitch.app "$work/MonitorSwitch.app"
ln -s /Applications "$work/Applications"
hdiutil create -volname "MonitorSwitch $version" -srcfolder "$work" -fs HFS+ -format UDZO -ov "MonitorSwitch-$version.dmg"
