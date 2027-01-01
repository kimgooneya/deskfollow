#!/bin/zsh
# 앱을 빌드해 설치 프로그램(MonitorSwitch-버전.pkg)으로 묶는다.
set -e
cd "${0:A:h}"
./build.sh
version=$(<../VERSION)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir "$work/root"
ditto MonitorSwitch.app "$work/root/MonitorSwitch.app"

# 기본값으로 두면 설치 프로그램이 같은 앱을 다른 폴더(예: 빌드 폴더)에서 찾아 그 자리에 덮어쓴다.
cat > "$work/component.plist" <<P
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><array><dict>
<key>RootRelativeBundlePath</key><string>MonitorSwitch.app</string>
<key>BundleIsRelocatable</key><false/>
<key>BundleIsVersionChecked</key><false/>
<key>BundleHasStrictIdentifier</key><true/>
<key>BundleOverwriteAction</key><string>upgrade</string>
</dict></array></plist>
P
cat > "$work/distribution.xml" <<P
<?xml version="1.0" encoding="utf-8"?>
<installer-gui-script minSpecVersion="2">
    <title>MonitorSwitch $version</title>
    <welcome file="welcome.html" mime-type="text/html"/>
    <options customize="never" require-scripts="false" hostArchitectures="arm64"/>
    <domains enable_anywhere="false" enable_currentUserHome="false" enable_localSystem="true"/>
    <volume-check><allowed-os-versions><os-version min="14.0"/></allowed-os-versions></volume-check>
    <choices-outline><line choice="app"/></choices-outline>
    <choice id="app" title="MonitorSwitch"><pkg-ref id="local.monitorswitch.pkg"/></choice>
    <pkg-ref id="local.monitorswitch.pkg" version="$version">component.pkg</pkg-ref>
</installer-gui-script>
P

pkgbuild --root "$work/root" --component-plist "$work/component.plist" --install-location /Applications \
    --identifier local.monitorswitch.pkg --version "$version" --scripts installer/scripts "$work/component.pkg"
productbuild --distribution "$work/distribution.xml" --resources installer/resources --package-path "$work" "MonitorSwitch-$version.pkg"
