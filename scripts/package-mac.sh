#!/bin/bash
# Builds Gamey.app (the app, the `gamey` command line inside it, and a snapshot of the recipes) and a zip to share.
#
#   scripts/package-mac.sh [version]        → dist/Gamey.app, dist/Gamey-<version>.zip
#
# The app is self-contained (no .NET install needed) and signed ad hoc. People who download it from the internet
# open it the first time with right-click › Open (it isn't notarized). Recipes come along as a snapshot; "Update
# recipes" in the app then keeps its own git copy up to date.
set -euo pipefail

cd "$(dirname "$0")/.."
VERSION="${1:-$(git describe --tags --always 2>/dev/null || echo 0.1.0)}"
VERSION="${VERSION#v}"
# .NET needs a numeric version (1.2.3); without a tag git describe gives a commit hash, which stays the label only.
NUMERIC="$(echo "$VERSION" | grep -Eo '^[0-9]+(\.[0-9]+){0,3}' || true)"
NUMERIC="${NUMERIC:-0.1.0}"
RID=osx-arm64
OUT=dist
APP="$OUT/Gamey.app"
PUBLISH="$OUT/publish"

rm -rf "$APP" "$PUBLISH"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

echo "▸ Publishing the app and the command line ($RID, self-contained)…"
for project in src/Gamey.App src/Gamey.Cli; do
  dotnet publish "$project" -c Release -r "$RID" --self-contained -p:Version="$NUMERIC" -o "$PUBLISH" > "$OUT/publish.log" 2>&1 \
    || { grep -E "error" "$OUT/publish.log" | sort -u; echo "✖ publishing $project failed (full log: $OUT/publish.log)"; exit 1; }
done
cp -R "$PUBLISH"/ "$APP/Contents/MacOS/"
mv "$APP/Contents/MacOS/Gamey.Cli" "$APP/Contents/MacOS/gamey"

echo "▸ Adding the recipes snapshot…"
cp -R recipes "$APP/Contents/Resources/recipes"
cp THIRD-PARTY-NOTICES.md "$APP/Contents/Resources/"

# The shader warm-up reads a game's shaders with AnimeStudio (MIT), built here from a pinned commit. GAMEY_SKIP_EXTRACTOR=1
# leaves it out for a quick build (the warm-up then says its extractor is missing).
if [ "${GAMEY_SKIP_EXTRACTOR:-}" = "1" ]; then
  echo "▸ Skipping the shader extractor (GAMEY_SKIP_EXTRACTOR=1)"
else
  scripts/shader-extract/build.sh "$APP/Contents/Resources/tools/shader-extract"
fi

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Gamey</string>
  <key>CFBundleDisplayName</key><string>Gamey</string>
  <key>CFBundleIdentifier</key><string>dev.gamey.app</string>
  <key>CFBundleExecutable</key><string>Gamey.App</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>${VERSION}</string>
  <key>CFBundleVersion</key><string>${NUMERIC}</string>
  <key>LSMinimumSystemVersion</key><string>15.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.games</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST

echo "▸ Signing (ad hoc)…"
codesign --force --deep --sign - "$APP" >/dev/null
codesign --verify --deep --strict "$APP"

echo "▸ Zipping…"
ZIP="$OUT/Gamey-$VERSION.zip"
rm -f "$ZIP"
ditto -c -k --keepParent "$APP" "$ZIP"
rm -rf "$PUBLISH"

echo "✔ $APP"
echo "✔ $ZIP ($(du -h "$ZIP" | cut -f1))"
echo "  The command line inside it:  $APP/Contents/MacOS/gamey"
