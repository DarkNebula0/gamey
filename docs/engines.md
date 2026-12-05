# Engines: how Gamey builds and runs Wine

An **engine** (`recipes/engines/*.yml`) is a Wine that Gamey builds from source, with exactly the patches a bottle's
features ask for. The schema of engine files is in [recipe-schema.md](recipe-schema.md#building-an-engine).

## Fingerprint: which bottles share a build

Engine file + base source + every patch (content hash, strip level) **in order** ⇒ a fingerprint, e.g.
`cx-wine-26.3-2fd5eca8`. Bottles with the same fingerprint share one built engine under `<storage>/engines/`.

- A feature without patches never changes the engine. `--debug` and `--try` refuse anything that would.
- Patch order: what a patch names under `after:` comes first; then the recipe's own order; then the bottle's own
  features (`gamey bottle feature add`) **by feature name**, so switching them on in another order gives the same build.
- `gamey bottle show <bottle>` shows the fingerprint, `gamey recipe inspect <recipe>` the patch order.

## Build order

`gamey engine build --bottle <bottle>` (or `--recipe <recipe>`) runs these units; each one is skipped when its inputs
didn't change since the last build:

1. **dependencies**: tools (shared by all engines) and libraries (freetype, gnutls, …) for this engine.
2. **unpack wine source**: keyed on the source archive *and the whole patch series*, so a changed patch gets a fresh tree.
3. **patches**, one unit each, in series order.
4. **Wine** build steps (configure, make, install).

Because the libraries come before the patches, changing a patch keeps them. Logs of every step:
`<storage>/work/<engine>/logs/`. `--from <step>`, `--clean`, `--force` and Ctrl+C (continue later) work as before.

## Compiler cache (ccache)

Every compiler the build calls (clang, gcc and the mingw cross compilers) goes through
[ccache](https://ccache.dev). Gamey links them in `<storage>/cache/ccache-bin`, puts that folder first in `PATH` and
keeps the cache in `<storage>/cache/ccache` (limit 50 GB). After the build it prints the hit rate.

- A Wine build after changing a patch takes about 6 minutes instead of 20+ (99 % hits).
- The engine brings its own ccache (a pinned release binary, the first tool under `dependencies:`), so no Homebrew is
  needed; a ccache on `PATH` or from Homebrew is used if there is one. `--no-ccache` builds without it.

## Building from the app

The Library's **Build engine** button does the same as `gamey engine build --bottle <bottle>`, for people who never
open a terminal (`EngineReadiness`, `Library.BuildEngineAsync`):
- First it lists what the Mac needs. Apple's Command Line Tools (compiler, SDK, make, flex, m4, git) and Rosetta get
  an **Install** button that opens macOS's own installer (Rosetta asks for an administrator password). Tools under the
  engine's `dependencies:` (ccache, llvm-mingw, bison, pkgconf) Gamey installs itself during the build. Less than
  10 GB free space blocks the build.
- Then a progress bar counts the steps (`EngineBuilder.StepCount`), shows the current step and its latest output line,
  and **Stop** keeps everything done so far: the next press continues there.
- When the engine is built, the bottle is set up and the button says **Play**.

## The Game Mode app

macOS turns Game Mode on only for a process whose executable is the main executable of an app bundle that declares
itself a game; Wine processes run its bare loader. The patch `wine-ntdll-syscall-log` (feature `game-mode`) makes
ntdll start the programs named in `WINE_GAME_MODE` from `<engine>/lib/wine/game-mode/<Game>.app/Contents/MacOS/wine`,
**but only if that bundle exists**. Otherwise the game starts normally, silently without Game Mode.

Gamey makes the bundle when a bottle starts and `WINE_GAME_MODE` names a program (`src/Gamey.Core/Engines/GameModeApp.cs`):

- a copy of the engine's loader (`lib/wine/x86_64-unix/wine`) with its own `LC_UUID` (macOS keys local-network
  permission by it);
- `Info.plist` = the loader's embedded one plus `LSApplicationCategoryType: public.app-category.action-games`,
  `LSSupportsGameMode`, `GCSupportsGameMode` and identifier `dev.gamey.game.<name>`;
- signed **ad hoc without the hardened runtime**: the loader itself is unsigned, and the hardened runtime would drop
  the `DYLD_*` variables that D3DMetal and Gamey's shims need.

It is made once per engine folder, including the copy with runtimes merged in (`…+d3dmetal-4.0-beta3`). Check it works:
`lsof -p <pid of Overwatch.exe> | grep game-mode` shows the bundle's executable, and macOS shows its Game Mode notice.
`gamey start <bottle> --debug game-mode-off` starts without it, for comparing.
