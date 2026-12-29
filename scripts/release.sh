#!/bin/bash
# Publishes a version of Gamey: builds and signs the app, lets Apple check it, puts it on GitHub as a release, and
# updates the Homebrew cask (scripts/homebrew/gamey.rb) in the tap repository.
#
#   scripts/release.sh 1.0.0
#
# Needs what docs/release.md describes, and `gh` logged in. It asks once before anything becomes public. When it stopped
# half way, start it again: a zip that Apple has checked and a release that exists are used as they are.
set -euo pipefail

cd "$(dirname "$0")/.."
VERSION="${1:-}"
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Usage: scripts/release.sh <version>, e.g. 1.0.0"; exit 2; }
REPO=DarkNebula0/gamey
TAP=DarkNebula0/homebrew-gamey
ZIP="dist/Gamey-$VERSION.zip"
DONE="dist/Gamey-$VERSION.notarized"   # the checksum of the zip Apple has checked, and the commit it was built from

[ "$(git branch --show-current)" = main ] || { echo "✖ switch to main first"; exit 1; }
[ -z "$(git status --porcelain)" ] || { echo "✖ there are changes that aren't committed"; exit 1; }
git fetch --quiet origin main
[ "$(git rev-parse HEAD)" = "$(git rev-parse origin/main)" ] || { echo "✖ main here and on GitHub differ: push or pull first"; exit 1; }
gh repo view "$TAP" --json name > /dev/null || { echo "✖ the tap repository $TAP is missing"; exit 1; }
COMMIT="$(git rev-parse HEAD)"

if gh release view "v$VERSION" --repo "$REPO" > /dev/null 2>&1; then
  echo "▸ Version $VERSION is on GitHub already, using it…"
  WORK="$(mktemp -d)"; trap 'rm -rf "$WORK"' EXIT
  gh release download "v$VERSION" --repo "$REPO" --pattern "Gamey-$VERSION.zip" --dir "$WORK"
  SHA="$(shasum -a 256 "$WORK/Gamey-$VERSION.zip" | cut -d' ' -f1)"
else
  if [ ! -f "$ZIP" ] || [ "$(cat "$DONE" 2>/dev/null)" != "$(shasum -a 256 "$ZIP" | cut -d' ' -f1) $COMMIT" ]; then
    scripts/package-mac.sh "$VERSION" --notarize
    echo "$(shasum -a 256 "$ZIP" | cut -d' ' -f1) $COMMIT" > "$DONE"
  fi
  SHA="$(shasum -a 256 "$ZIP" | cut -d' ' -f1)"
  read -r -p "Publish Gamey $VERSION on GitHub and in Homebrew? [y/N] " answer
  [ "$answer" = y ] || { echo "Nothing was published."; exit 1; }
  gh release create "v$VERSION" "$ZIP" --repo "$REPO" --target "$COMMIT" --title "Gamey $VERSION" --generate-notes
  WORK="$(mktemp -d)"; trap 'rm -rf "$WORK"' EXIT
fi

echo "▸ Updating the Homebrew cask…"
gh repo clone "$TAP" "$WORK/tap" -- --quiet
mkdir -p "$WORK/tap/Casks"
sed -e "s/@VERSION@/$VERSION/" -e "s/@SHA256@/$SHA/" scripts/homebrew/gamey.rb > "$WORK/tap/Casks/gamey.rb"
git -C "$WORK/tap" add -A
if git -C "$WORK/tap" diff --cached --quiet; then
  echo "✔ the cask is up to date"
else
  git -C "$WORK/tap" commit --quiet -m "gamey $VERSION"
  git -C "$WORK/tap" push --quiet origin HEAD:main
fi
echo "✔ Gamey $VERSION:  brew install --cask darknebula0/gamey/gamey"
