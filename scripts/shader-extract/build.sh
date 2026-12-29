#!/bin/bash
# Builds the shader extractor that Gamey.app carries: AnimeStudio's command line tool (MIT, Variante/AnimeStudio,
# branch `endfield`), pinned to one commit, with these changes: macos.patch (build for plain net9.0 instead of Windows),
# petitplanet-pr147.patch (Petit Planet 1.0.0, a local port of the open upstream PR Escartem/AnimeStudio#147;
# check it from time to time, and once it is merged and Variante has it, move PIN and delete the patch),
# and without the parts Gamey doesn't need and may not pass on: FMOD's and Unity's code, a FLAC encoder (LGPL), and libraries
# for Windows, one of them with Autodesk's FBX SDK. Also without its list of keys for other games, which it writes into its own folder.
# left-out/ has the small classes that stand in for them.
# Self-contained, so people need no .NET install. Nothing of it is kept in this repository except these changes.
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
# Local port until https://github.com/Escartem/AnimeStudio/pull/147 is merged (see the patch's header).
git -C "$SRC" apply "$PWD/scripts/shader-extract/petitplanet-pr147.patch"

rm -rf "$SRC/AnimeStudio.Utility/Unity.CecilTools" "$SRC/AnimeStudio.Utility/Unity.SerializationLogic" "$SRC/AnimeStudio.Utility/FMOD Studio API"
cp scripts/shader-extract/left-out/AudioClipConverter.cs scripts/shader-extract/left-out/TypeDefinitionConverter.cs "$SRC/AnimeStudio.Utility/"
cp scripts/shader-extract/left-out/EndfieldVgmstreamConverter.cs "$SRC/AnimeStudio/Endfield/Audio/"
cp scripts/shader-extract/left-out/UnityCNManager.cs "$SRC/AnimeStudio/"
sed -i '' -e '/CUETools\.Codecs\.FLAKE/d' "$SRC/AnimeStudio/AnimeStudio.csproj"

echo "▸ Building the shader extractor (osx-arm64, self-contained)…"
rm -rf "$OUT"
mkdir -p "$OUT"
dotnet publish "$SRC/AnimeStudio.CLI/AnimeStudio.CLI.csproj" -c Release -r osx-arm64 --self-contained \
  -p:DebugType=None -p:DebugSymbols=false -o "$OUT" > "$SRC/publish.log" 2>&1 \
  || { grep -E "error" "$SRC/publish.log" | sort -u | head; echo "✖ building the shader extractor failed (log: $SRC/publish.log)"; exit 1; }
rm -rf "$OUT/x64" "$OUT/x86" "$OUT/AnimeStudio.Ooz.dll"   # for Windows
cp "$SRC/LICENSE" "$OUT/LICENSE-AnimeStudio.txt"
cp "$SRC/AnimeStudio.Utility/CSspv/LICENSE" "$OUT/LICENSE-CSspv.txt"
echo "✔ $OUT ($(du -sh "$OUT" | cut -f1))"
