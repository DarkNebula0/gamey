#!/bin/sh
# Builds XarchProbe.app: signed with YOUR identity and a provisioning profile that grants
# com.apple.developer.cross-architecture-support (the same ones the Apple silicon engine uses).
# Identity/profile: GAMEY_CODESIGN_IDENTITY / GAMEY_PROVISIONING_PROFILE, else codesign_identity / provisioning_profile in Gamey's settings.yml.
set -e
here=$(cd "$(dirname "$0")" && pwd)
settings="$HOME/Library/Application Support/Gamey/settings.yml"
get() { [ -f "$settings" ] && sed -n "s/^$1: *//p" "$settings" | head -1; }
id=${GAMEY_CODESIGN_IDENTITY:-$(get codesign_identity)}
profile=${GAMEY_PROVISIONING_PROFILE:-$(get provisioning_profile)}
[ -n "$id" ] && [ -n "$profile" ] && [ -f "$profile" ] || { echo "need a signing identity and provisioning profile (see the comment above)"; exit 1; }
# the bundle ID must be the profile's app ID (TEAMID.com.example.Name)
appid=$(security cms -D -i "$profile" | plutil -extract 'Entitlements.com\.apple\.application-identifier' raw -o - -)
bundle=${appid#*.}
out=${1:-$here/build}
app="$out/XarchProbe.app"
rm -rf "$app"; mkdir -p "$app/Contents/MacOS"
clang -arch arm64 -O2 -Wall -o "$app/Contents/MacOS/xarch-probe" "$here/probe.c" -lpthread
cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>xarch-probe</string>
<key>CFBundleIdentifier</key><string>$bundle</string>
<key>CFBundleName</key><string>XarchProbe</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleVersion</key><string>1</string>
</dict></plist>
PLIST
cp "$profile" "$app/Contents/embedded.provisionprofile"
cat > "$out/entitlements.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>com.apple.developer.cross-architecture-support</key><true/>
<key>com.apple.security.get-task-allow</key><true/>
</dict></plist>
PLIST
codesign -f -s "$id" --entitlements "$out/entitlements.plist" "$app"
echo "built $app/Contents/MacOS/xarch-probe"
