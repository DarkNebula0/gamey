#!/bin/bash
# Builds the shader extractor that Gamey.app carries: AnimeStudio's command line tool (MIT, Variante/AnimeStudio,
# branch `endfield`), pinned to one commit, with one small change (macos.patch: build for plain net9.0 instead of
# Windows). Self-contained, so people need no .NET install. Nothing of it is kept in this repository except the patch.
#
#   scripts/shader-extract/build.sh <output folder>
set -euo pipefail

cd "$(dirname "$0")/../.."
OUT="${1:?Give the output folder, e.g. dist/Gamey.app/Contents/Resources/tools/shader-extract}"
URL="https://github.com/Variante/AnimeStudio.git"
PIN="a14566c42ce1d02b4fc943ebcd7115bd42c20c7a"
SRC="dist/cache/AnimeStudio-${PIN:0:8}"

if [ ! -d "$SRC/.git" ]; then
  echo "▸ Fetching AnimeStudio ${PIN:0:8}…"
  mkdir -p "$(dirname "$SRC")"
  git clone --quiet "$URL" "$SRC"
fi
git -C "$SRC" checkout --quiet --force "$PIN"
git -C "$SRC" clean -fdxq
git -C "$SRC" apply "$PWD/scripts/shader-extract/macos.patch"

echo "▸ Building the shader extractor (osx-arm64, self-contained)…"
rm -rf "$OUT"
mkdir -p "$OUT"
dotnet publish "$SRC/AnimeStudio.CLI/AnimeStudio.CLI.csproj" -c Release -r osx-arm64 --self-contained \
  -p:DebugType=None -p:DebugSymbols=false -o "$OUT" > "$SRC/publish.log" 2>&1 \
  || { grep -E "error" "$SRC/publish.log" | sort -u | head; echo "✖ building the shader extractor failed (log: $SRC/publish.log)"; exit 1; }
cp "$SRC/LICENSE" "$OUT/LICENSE-AnimeStudio.txt"
echo "✔ $OUT ($(du -sh "$OUT" | cut -f1))"
