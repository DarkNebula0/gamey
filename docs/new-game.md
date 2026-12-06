# Setting up another game

The Overwatch 2 recipes are built from generic parts, so most of them carry over. This is the path from nothing to a
tested bottle. Follow [recipe-style.md](recipe-style.md) for every file you write.

## 1. A setup recipe

`recipes/<game>-<launcher>.yml`. Start from `overwatch-base.yml` (the parts every Overwatch bottle shares) plus
`overwatch-battlenet.yml` (the launcher), or press **New recipe** in Recipe Studio.

```yaml
# ─────────────────────────────────────────────────────────────
#  My Game – via Steam
#  D3DMetal graphics, raw mouse input and Game Mode for My Game.
#  Use:  gamey bottle create <name> --recipe mygame-steam
# ─────────────────────────────────────────────────────────────
name: My Game (Steam)
description: My Game installed and started through Steam.
author: You
kind: recipe

engine: cx-wine-26.3
game_program: MyGame.exe          # the game's own .exe – features use it as {game_program}

wine:
  sync: msync
  architecture: 64-bit
  windows_version: Windows 10

uses:
  - feature: metal
    options:
      - hud
  - feature: rosetta-compat
  - feature: raw-mouse
  - feature: game-mode
  - feature: smooth-registry-save
  - feature: object-directory-fix

launch:
  program: C:\Program Files (x86)\Steam\steam.exe
  arguments: -applaunch 12345
```

`game_program` is the one game-specific line the generic features need. Without it, a recipe that uses `game-mode` or
`raw-mouse` gets an error that says so.

## 2. Which features, and why

| Feature | What it gives | Reuse for |
|---|---|---|
| `metal` | Apple's D3DMetal for DirectX 11/12 (`hud` option: Metal overlay) | any DirectX 11/12 game |
| `rosetta-compat` | AVX under Rosetta, Windows copy-on-write memory | every game (settings only) |
| `raw-mouse` | raw mouse motion for aiming (`input-stats` debug tag) | games with mouse look |
| `precise-mouse` | Recall's precise timing on top of raw-mouse; options `faster-keys`, `high-precision` | try per bottle first |
| `game-mode` | macOS Game Mode via an app bundle, fewer Rosetta freezes | every game |
| `smooth-registry-save`, `object-directory-fix` | no 30 s pauses; a Wine argument fix | every game |
| `retina` | Wine's Retina mode | Macs with a Retina main display |
| `battlenet-client`, `battlenet-dpi`, `battlenet-services` | Battle.net draws, is readable, shows Play instead of Update | Blizzard games |
| `metalfx-dlss` | DLSS calls run on MetalFX (`nvidia` option: look like NVIDIA) | games with DLSS, per bottle |
| `macos-tts` | text read aloud through Windows SAPI uses the Mac's voices (`english` option: US English by default) | games with text-to-speech |
| `d3dmetal-pso-fix` | repairs for D3DMetal (`fix`, `no-aliasing`, `timestamps`) | when a DX12 game draws wrongly, per bottle |
| `diagnostics` | Wine log channels as debug tags | troubleshooting |
| `ace-anticheat` | the kernel functions, `lsass.exe`, timing and Rosetta fault handling Tencent's ACE drivers need (`ace-log` debug tag) | games with ACE (Endfield, …) |
| `tenprotect-compat` | int3 dispatcher stubs for the TenProtect/VMProtect shell; limited to the programs named in the patch | Endfield (add a name to the patch for others) |
| `msync-fixes` | msync wait-for-all rollback, wineserver doesn't grow | games with many waiting threads (Unity) |
| `blur-behind-windows` | rounded, see-through launcher windows without a black frame | launchers like GRYPHLINK |

Features with patches (`raw-mouse`, `game-mode`, `battlenet-*`, `precise-mouse`, …) need an engine build; Gamey
works out which one and shares it between bottles with the same patches.

## 3. Make, build, start

```sh
gamey recipe inspect mygame-steam            # what it adds up to, and any problems
gamey engine build --recipe mygame-steam     # ~6 min with the compiler cache, 20+ the first time
gamey bottle create mygame --recipe mygame-steam --verify
gamey start mygame
```

## 4. Tune one bottle without touching the recipe

```sh
gamey bottle feature add mygame precise-mouse          # this bottle only (then: gamey engine build --bottle mygame)
gamey start mygame --try precise-mouse:faster-keys     # an option for one run
gamey start mygame --try -metal:hud                    # one run without an option
gamey start mygame --debug input-stats                 # logging for one run
gamey bottle debug on mygame input-stats               # keep a debug tag on
```

When a per-bottle feature has proven itself for every bottle of the game, move it into the recipe's `uses`.

## 5. Something the game needs that no feature has

Write a feature (`recipes/features/<name>.yml`) rather than putting settings straight into the recipe, as soon as
another game could use it. Settings go under `environment`/`registry`, choices under `options`, logging and
comparisons under `debug`. Wine source changes are a patch (`recipes/patches/<name>.yml`, pinned by sha256) that the
feature lists under `patches:`. See [recipe-schema.md](recipe-schema.md) for every key.

## 6. Smooth first appearances (Unity games on DirectX 11)

If the game stutters when something new appears, add `- feature: shader-warmup` and a `shader_warmup:` block so Gamey
builds the pipelines before the game starts. See [shader-warmup.md](shader-warmup.md).
