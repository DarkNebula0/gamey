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

## Removing unused engines

`gamey engine prune` lists the built engines no bottle uses, with their sizes, and deletes them after a yes (`--yes`
doesn't ask).

- An engine is in use when a bottle's `bottle.yml` asks for its fingerprint, or its lock file or settings name a Wine in
  its folder. The engine and its `+runtime` copies count together. So do engines a running process or `GAMEY_WINE`
  comes from.
- Nothing is deleted while a bottle can't be read or an engine is being built.
- Only `<engine>-<fingerprint>[+…]` folders in the current storage folder are touched. `engine clean` removes build files.
- An engine no bottle asks for yet counts as unused: one built with `engine build --recipe`, by the app's first-time
  setup before there is a bottle, or for the controller switch before it is flipped again.
- A folder is renamed to `<name>.deleting` before it is deleted; what an interrupted run left goes the next time.
- The copies share disk blocks (APFS clones), so less space may come free than the sizes add up to.

## Two engines

| Engine | Wine | Runs as | 32-bit x86 games | Graphics |
|---|---|---|---|---|
| `cx-wine-26.3` | CodeWeavers' CrossOver 26.3 (Wine 11.0) | Intel, under Rosetta | Rosetta runs them (WoW64) | D3DMetal (DX11/12), wined3d |
| `wine-12.0-rc1-arm64` | upstream Wine 12.0-rc1 | native Apple silicon (macOS 27) | FEX-Emu (`x86-emulator` feature) | mtld3d (DX9 on Metal; needs feature `metal-d3d-host`), MoltenVK for DXVK, wined3d |

CodeWeavers patches (`base: crossover-26.3`) don't fit the upstream engine, so features with patches (game-mode,
msync-fixes, command-q, …) can't be used on it yet.

### Signing the Apple silicon engine

ARM64 Wine needs Apple's restricted entitlement `com.apple.developer.cross-architecture-support` (4 KB pages and x86
memory layout for emulated code). Wine's build signs `wine.app` with it, but only a real identity plus a provisioning
profile that grants it can give it; signed ad hoc, Wine crashes at launch. So this engine needs an Apple developer account:

1. In the developer account, make a macOS App ID with the **Cross-Architecture Support** capability and a development
   provisioning profile for it and this Mac.
2. Tell Gamey, in its `settings.yml` (`~/Library/Application Support/Gamey/settings.yml`), never in a recipe:
   ```yaml
   codesign_identity: "Apple Development: … (TEAMID)"     # or its SHA-1 from: security find-identity -v -p codesigning
   provisioning_profile: /path/to/Gamey_Wine.provisionprofile
   ```
   `GAMEY_CODESIGN_IDENTITY` / `GAMEY_PROVISIONING_PROFILE` override them.
3. `gamey engine doctor wine-12.0-rc1-arm64` checks both (need `cross-arch-signing`); the build refuses to start without
   them. Build steps get them as `{codesign_identity}` and `{provisioning_profile}`.

The engine's assemble step never re-signs `wine.app`; its own `check` step fails if the entitlement or the embedded
profile is missing. Wine doesn't sign with the hardened runtime, so the ad hoc signed libraries (MoltenVK, gnutls) and
`DYLD_*` settings still work.

### x86 emulation on Apple silicon

WoW64 on ARM64 loads an x86 emulator DLL named by `HKLM\Software\Microsoft\Wow64\x86` (default `xtajit.dll`, which Wine
doesn't ship). The engine brings FEX-Emu's `libwow64fex.dll` (from the FEX project's own package) into
`lib/wine/aarch64-windows/`; the `x86-emulator` feature writes the registry value. FEX's Linux helper library is left out
(it can't load on macOS), so FEX runs without hardware TSO control.

## Build order

`gamey engine build --bottle <bottle>` (or `--recipe <recipe>`) runs these units; each one is skipped when its inputs
didn't change since the last build:

1. **dependencies**: tools (shared by all engines) and libraries (freetype, gnutls, …) for this engine.
2. **unpack wine source**: keyed on the source archive *and the whole patch series*, so a changed patch gets a fresh tree.
3. **patches**, one unit each, in series order.
4. **Wine** build steps (configure, make, install).

Because the libraries come before the patches, changing a patch keeps them. Logs of every step:
`<storage>/work/<engine>/logs/`. `--from <step>`, `--clean`, `--force` and Ctrl+C (continue later) work as before. When the storage folder has a space or another special character in its path (the default one does), engines are built in `~/Library/Gamey` instead and only the finished engine is moved over: make and autotools can't handle such paths.

## Compiler cache (ccache)

Every compiler the build calls (clang, gcc and the mingw cross compilers) goes through
[ccache](https://ccache.dev). Gamey links them in `<storage>/cache/ccache-bin`, puts that folder first in `PATH` and
keeps the cache in `<storage>/cache/ccache` (limit 50 GB). After the build it prints the hit rate.

- A Wine build after changing a patch takes about 6 minutes instead of 20+ (99 % hits).
- The engine brings its own ccache (a pinned release binary, the first tool under `dependencies:`), so no Homebrew is
  needed; a ccache on `PATH` or from Homebrew is used if there is one. `--no-ccache` builds without it.

## Building from the app

The app builds what a game needs by itself, for people who never open a terminal: the first-time setup builds the engine
the Steam games share, and **Install** (or a version that needs another engine) builds the game's. It does the same as
`gamey engine build --bottle <bottle>` (`EngineReadiness`, `Library.FinishAsync`):
- Apple's Command Line Tools (compiler, SDK, make, flex, m4, git) and Rosetta come first, each with a button that opens
  macOS's own installer (Rosetta asks for an administrator password). Tools under the engine's `dependencies:` (ccache,
  llvm-mingw, bison, pkgconf) Gamey installs itself during the build. Less than 10 GB free space blocks the build.
- A progress bar counts the steps (`EngineBuilder.StepCount`). **Stop**, or quitting Gamey, keeps everything done so far:
  **Continue** goes on there. Games are prepared one after another.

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

It is made once per engine folder, including the copy with runtimes merged in (`…+d3dmetal-4.0-beta4`). Check it works:
`lsof -p <pid of Overwatch.exe> | grep game-mode` shows the bundle's executable, and macOS shows its Game Mode notice.
`gamey start <bottle> --debug game-mode-off` starts without it, for comparing.
