# Shader warm-up

The first time a game draws something new, the Mac builds the matching graphics pipeline, which costs 60–110 ms
and shows up as a stutter. Gamey builds those pipelines **before the game starts**, so the first appearance of a new effect, character or
map part is as smooth as the tenth.

There are two tiers:

| Tier | What is built | Works for | Needs |
|---|---|---|---|
| `learned` | every pipeline your own play recorded | any DirectX 11 game on D3DMetal | `- feature: shader-warmup` |
| `common` | everything the game's shader assets can draw, shaped by what play recorded | Unity games (read with AnimeStudio) | the feature and a `shader_warmup:` block |

Players do nothing: `gamey start <bottle>` (or the app's Play) prepares the shaders first, and every later start
checks in about a second and compiles nothing.

## What happens on a start

1. **Version.** The files the recipe names as `version` are fingerprinted. A game update changes them.
2. **Read the game's shaders** (once per game version). A bundled extractor (AnimeStudio, MIT, see
   [THIRD-PARTY-NOTICES](../THIRD-PARTY-NOTICES.md)) reads the shader programs out of the game's data blocks. It only
   reads; the game's files are untouched. Per block Gamey keeps a small catalog and the shader bytecode
   (`<bottle>/warmup/assets`, about 300 MB for Endfield) and deletes the extractor's scratch output (6.6 GB).
3. **Plan.** Every vertex/pixel shader pair the assets can draw is combined with the formats, blend states and
   vertex layouts that *your own play* showed for the same kind of pass and the same vertex inputs.
4. **Compile.** A helper program (built from source shipped inside Gamey, run inside the bottle under the game's
   program name, because D3DMetal keeps its cache per program name) compiles the plan with several threads. Only what
   the driver doesn't have yet is compiled; a plan with nothing new costs nothing.

For Endfield the first run takes about 10 minutes (reading 3 min, compiling 6.5 min) and leaves a 1.5 GB cache of
the driver; the next starts take a second.

## In the app

Pressing **Play** does the same as `gamey start`. While there is real work (the first start, or after a game update)
a bar shows what Gamey is doing: reading the game's shaders, working out what the game can draw, compiling. **Skip** starts
the game now; what was finished is kept and the next start carries on. A start with nothing to do shows no panel.

## It learns on this Mac

With the `shader-warmup` feature the D3DMetal shim records, for every pipeline the game draws with, its shaders,
formats, blend state and vertex layout (`<bottle>/warmup/record`, a few MB). Nothing is shipped or shared: a game's
recipe says only where its shader files are. The **first** play on a fresh install is therefore partly cold
(it is recorded); from the second start on the plan covers what the first play showed and everything the assets
can draw in the same way. Each further play widens it: after one more session of Endfield the plan grew from 56,000
to 74,000 pipelines and covered all 19 stalls the previous start had left.

## When it runs again

| What changed | What happens |
|---|---|
| Nothing | A second of checking |
| You played (new things were learned) | Only the new pipelines are compiled |
| The game updated | Its shaders are read again (only blocks whose index changed), the plan is remade, new pipelines compiled |
| macOS, the GPU driver or the engine changed, or macOS cleaned the driver's cache | Everything is compiled again |
| The game is running | Nothing; it is prepared at the next start (the game would overwrite the cache when it ends) |
| The extractor or anything else fails | A note is printed and the game starts anyway |

## In a recipe

Any DirectX 11 game, `learned` tier only: the feature is enough.
```yaml
uses:
  - feature: shader-warmup
```
(A `shader_warmup:` block with only `tiers: [learned]` and `jobs:` works too. It needs no extractor, data or version.)

A Unity game, both tiers:
```yaml
uses:
  - feature: shader-warmup          # records what the game draws, on this Mac only

shader_warmup:
  extractor: animestudio            # the only one so far (Unity games)
  game: ArknightsEndfield           # the name the extractor knows the game by
  data: Endfield_Data/StreamingAssets/VFS     # where the game keeps its data blocks, inside its install
  blocks:                           # optional: the blocks that hold shaders; without it every block under 2 GB is read
    - 0CE8FA57
  version:                          # files whose contents change when the game updates (* and ? work in every segment)
    - Endfield_Data/StreamingAssets/VFS/*/*.blc
    - config.ini
  jobs: 8                           # helper threads, 1–16
  tiers:                            # learned: what you played; common: the rest of what the assets can draw
    - learned
    - common
```

The game must be one that draws with DirectX 11 on D3DMetal (the shim records and the helper replays DirectX 11), and
the feature's scope says so (`graphics_api: dx11`). For a new Unity game: find the folder with its data blocks and the `.blc` index files, name the game the way
AnimeStudio does, and read it once with `gamey warmup extract` to see whether shaders come out.

## Commands

```sh
gamey start <bottle>                      # prepares first; --no-warmup skips it, GAMEY_WARMUP=off turns it off
gamey warmup ensure <bottle>              # prepare now, without starting the game
gamey warmup status <bottle>              # what was read, learned, planned and compiled
gamey warmup purge <bottle> [--all]       # start over (keeps what play taught unless --all)
gamey warmup extract|plan|run <bottle> …  # the steps one by one, for debugging
```

For a build from source without the app, point `GAMEY_SHADER_EXTRACT` at a folder built by
`scripts/shader-extract/build.sh`.

## What was measured (Arknights: Endfield, M-series Mac, DirectX 11 on D3DMetal)

| Start | First draws that took ≥ 3 ms |
|---|---|
| Cold driver cache | 196 slow pairs in the first minutes |
| Replaying one recorded session | 76 |
| Plan from the assets plus one session of learning | 7 of 636 (1 %) |
| The same plan after a second session | 19 of 566 (3.4 %), worst 54 ms (new areas, all covered by the next plan) |

The stalls left after this (loading a scene, a zip line over the map) are not shaders: the render thread is idle
while the game loads and unpacks data.

## HoYoverse games (Petit Planet)
HoYoverse keeps every data block as one `.blk` file in a single folder (Petit Planet: 1,936 files, 12 GB in
`PetitPlanet_Data/StreamingAssets/AssetBundle/blocks/00`). A block can therefore also be **a file**: `data:` is the
folder, `blocks:` names the files that hold shaders (Petit Planet: 43 files, 465 MB). Without `.blc` index files a file
block's name, size and time decide when it is read again. To find the files, read the whole folder once with the
extractor (about 1.5 minutes) and list those that gave shaders.

Unity 2022 keeps each stage as its own program, so a vertex and a pixel program don't share a blob. The catalog pairs
them per pass by keywords, as Unity does (each stage drops the keywords it doesn't use): a pixel variant goes with the
vertex variant whose keywords are the largest part of its own, and the other way round.

Petit Planet 1.0.0 needs AnimeStudio's game type `Planet` (`game: Planet`). It comes from the open upstream pull request
[Escartem/AnimeStudio#147](https://github.com/Escartem/AnimeStudio/pull/147), carried as a **local port**
(`scripts/shader-extract/petitplanet-pr147.patch`) until it is merged and Variante's fork has it; then the pin moves and
the patch goes. Measured: 747 of 752 shaders, 4,259 pairs, 14,342 pipelines compiled in 2 minutes (640 MB driver cache).

## Limits

- **A game update installed by the game's own launcher** is noticed at the next start from Gamey, not at the moment the
  launcher starts the game: that first run after the update is cold for whatever is new in the update (everything unchanged
  is still cached). Holding the game's own start back for minutes inside the launcher was judged worse than one cold run.
- **Anything the game does on its own thread** is outside this: loading a scene, an open world streaming in. Measured
  on Endfield (see the vault): one thread of the game spends one to three seconds in user mode, translated by Rosetta,
  while the disk, the graphics side and the Wine file layer take a small part of it.
- The helper and the recorder work for DirectX 11 through D3DMetal.
