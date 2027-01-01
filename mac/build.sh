#!/bin/zsh
set -e
cd "${0:A:h}"
app=MonitorSwitch.app
version=$(<../VERSION)
mkdir -p $app/Contents/MacOS $app/Contents/Resources
cp ../icon/app.icns ../icon/menubar.svg $app/Contents/Resources/
swiftc -O -enable-bare-slash-regex -target arm64-apple-macosx14.0 main.swift -o $app/Contents/MacOS/MonitorSwitch
cat > $app/Contents/Info.plist <<P
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleIdentifier</key><string>local.monitorswitch</string>
<key>CFBundleName</key><string>MonitorSwitch</string>
<key>CFBundleExecutable</key><string>MonitorSwitch</string>
<key>CFBundleIconFile</key><string>app</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>$version</string>
<key>LSMinimumSystemVersion</key><string>14.0</string>
</dict></plist>
P
codesign --force --sign - $app
