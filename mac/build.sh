#!/bin/zsh
set -e
cd "${0:A:h}"
app=MonitorSwitch.app
version=$(<../VERSION)
mkdir -p $app/Contents/MacOS $app/Contents/Resources
cp ../icon/app.icns ../icon/menubar.svg ../strings.json $app/Contents/Resources/
swiftc -O -enable-bare-slash-regex -target arm64-apple-macosx14.0 main.swift -o $app/Contents/MacOS/MonitorSwitch
cat > $app/Contents/Info.plist <<P
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleIdentifier</key><string>local.monitorswitch</string>
<key>CFBundleName</key><string>MonitorSwitch</string>
<key>CFBundleExecutable</key><string>MonitorSwitch</string>
<key>CFBundleIconFile</key><string>app</string>
<key>CFBundleDevelopmentRegion</key><string>en</string>
<key>CFBundleLocalizations</key><array><string>en</string><string>ko</string><string>ja</string><string>zh-Hans</string><string>zh-Hant</string><string>es</string><string>fr</string></array>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>$version</string>
<key>LSUIElement</key><true/>
<key>LSMinimumSystemVersion</key><string>14.0</string>
</dict></plist>
P
# 개발용 인증서가 있으면 그것으로 서명해야 다시 빌드해도 입력 모니터링 권한이 유지된다.
identity=$(security find-identity -v -p codesigning | awk '/Apple Development/ && !/REVOKED/ { print $2; exit }')
codesign --force --sign "${identity:--}" $app
