# Writing Gamey recipes

A **recipe** describes how to set up a game: which graphics layer to use, a few settings, what to install and what to start. You don't need to be a programmer. Open **Recipe Studio** (`dotnet run --project src/Gamey.App`), press **New recipe**, and fix whatever the Diagnostics tab points out – it tells you what's wrong and how to fix it.

Recipes live in `recipes/`. Components you can use (graphics layers, Wine) are **runtimes** in `recipes/runtimes/`.

## The basics
```yaml
name: Overwatch 2 (Steam)            # shown in lists
description: Overwatch 2 through Steam.
kind: recipe                         # recipe (default) or runtime

uses:                                # build on other things
  - recipe: overwatch-base           # another recipe, by file name
  - runtime: d3dmetal                # a runtime…
    version: "3.0"
    options: [slim, debug]           # …and which of its parts to switch on

setup:                               # installed when the bottle is created
  - install: steam                   # or: install_from_file: Setup.exe

launch:                              # what Play starts
  program: C:\Program Files (x86)\Steam\steam.exe
  arguments: -applaunch 2357570
```
Lines starting with `#` are notes for people. Indent with **spaces** (never tabs).

## All settings
| Setting | Meaning |
|---|---|
| `name`, `description`, `author` | Who and what |
| `kind` | `recipe` or `runtime` |
| `uses` | Recipes (`recipe:`) and runtimes (`runtime:` + `version:` + `options:`) this builds on |
| `wine` | `version`, `sync` (msync is fastest on macOS), `architecture` (64-bit / 32-bit), `windows_version` (Windows 11/10/8.1/8/7/XP), `program` (optional path to a Wine program) – these are what Gamey uses to set up the bottle's Wine |
| `environment` | Settings passed to the game when it starts (`NAME: "value"`) |
| `dll_overrides` | Per component: `native`, `builtin`, `native then builtin`, `builtin then native`, `disabled` |
| `setup` | Steps: `install: <name>`, `install_from_file: <file>`, `run: <script>` |
| `launch` | `program` and `arguments` |
| `scripts` | `after_setup`, `before_launch`, `after_exit` – each a list of `- run: \|` followed by the commands as a block (optional `name:`). The commands are part of the recipe – a `run:` that points at a file is an error. To use something from the internet, add a download step (url + sha256) |

## How recipes combine
- A recipe gets everything from what it `uses`, then adds its own. **Your own settings win.**
- `scripts` lists are added together (base scripts first); everything else is replaced.
- Recipes can't use each other in a loop – Studio shows the loop if you try.
- The **Effective config** tab shows the final result and which file and line each value came from.

## Writing a runtime
A runtime says what to download, where to put it, and which switches ("options") exist. See `recipes/runtimes/d3dmetal.yml` for a complete one.

Programs Gamey can't legally ship (like Apple's D3DMetal) are *brought by the user*. The recipe only holds a pointer and a checksum, never the file:

```yaml
versions:
  "4.0-beta3":
    download:
      type: login             # the link needs a signed-in account; or "manual" when there is no direct link
      url: https://…/Game_Porting_Toolkit_4.0_beta_3.dmg
      file: Game_Porting_Toolkit_4.0_beta_3.dmg   # the name it has in your Downloads folder
      sha256: 32ce…           # Gamey refuses any other file
      steps: [ plain-English steps for the person ]
    open:                     # disk images inside the disk image, opened in order
      - Evaluation environment for Windows games 4.0 beta 3.dmg
    copy:                     # what to take out of it, and where it goes in Gamey's runtime store
      - from: redist/lib/external/libd3dshared.dylib
        to: lib/external/
    into: engine              # "engine": Wine only finds these inside its own folder, so bottles that use this runtime run on a copy of the built engine with the files merged in (free on APFS). Without it the DLLs go into the bottle's system32.
```

`gamey runtime get d3dmetal` opens the link in your browser, waits for the file to appear in Downloads (Gamey never sees your Apple login), checks the checksum and imports it. A bottle whose recipe needs a runtime that isn't imported yet waits in the state `needs-runtime` and tells you what to do. `{runtime:name}` in a feature's settings is the folder of an imported runtime.

## Features: ready-made behaviour
A **feature** (`recipes/features/*.yml`, `kind: feature`) is a named piece of behaviour you switch on with one line:
```yaml
engine: cx-wine-26.3          # which Wine to run (see "Engines" below)
uses:
  - feature: metal            # Apple's D3DMetal graphics
    options: [hud]            # optional extras the feature offers
  - feature: raw-mouse
```
A feature can bring everything a recipe can: `environment`, `dll_overrides`, `registry`, `launch` flags, `setup` steps, `scripts`, other features and runtimes it `uses` – and **patches** to Wine itself. It can also say `needs_engine: [d3dmetal]` (abilities the Wine must have) and `conflicts: [other-feature]`. Your recipe's own settings always win over a feature's.

Lists (`scripts`, `setup`, `launch.arguments`) are added together, features first. Using the same feature twice is fine; its options are combined.

### Mac libraries a feature builds (`native:`)
A feature can bring a small Mac library as C source. Like test programs, the code is part of the YAML, never a file next to it:
```yaml
native:
  - name: d3dm-pso-shim        # small letters, digits, dashes
    arch: x86_64               # x86_64 (Wine runs under Rosetta) or arm64
    source: |
      #include <stdio.h>
      …
environment:
  DYLD_INSERT_LIBRARIES: "{native:d3dm-pso-shim}"
```
Gamey builds it with Xcode's compiler (`xcrun clang -dynamiclib`) when a bottle is made, refreshed or recreated, into `<storage>/tools/native/<name>-<fingerprint>.dylib`. The fingerprint covers the source and settings, so an edit builds a new file and equal sources share one. `{native:<name>}` in settings is that file. If it's missing when the bottle starts, Gamey says to run `gamey bottle refresh`. Two different libraries with the same name are an error. `recipes/features/d3dmetal-pso-fix.yml` is the example.

### Debug tags: logging and switches only when you want them
A feature can offer **debug tags**: logging (`kind: log`, only observes) or switches for comparing (`kind: flag`, changes
behaviour). They are off until you switch them on, and they work in **any** bottle. If the bottle doesn't use the tag's
feature, the feature is brought in for it, including its `native:` libraries.
```yaml
debug:
  compute:
    description: Logs every compute shader.     # required: one line, shown in gamey debug list
    kind: log                                    # log (default) or flag
    environment:                                 # like options: environment / dll_overrides / launch
      GAMEY_PSO_LOG_COMPUTE: "1"
```
- `gamey debug list [<bottle>]` lists every tag (feature, kind, description). With a bottle, `●` marks the ones that are on.
- **For one run**: `gamey start <bottle> --debug caps,compute`, or `gamey run --debug … <bottle> <program>`. Nothing is saved.
- **For a bottle**: `gamey bottle debug on <bottle> <tag>…` and `… off …`. Stored in `bottle.yml` (`debug_tags`) and kept
  across refresh and recreate. Other bottles are not affected.
- Name a tag as `feature:tag`, or just `tag` when only one feature has it. Tags are applied last, so they win over the
  recipe. Tags that set the same variable (e.g. the `WINEDEBUG` ones in `diagnostics`) don't combine: the last one wins.
  For your own mix there is `--wine-debug` / `--env`.
- Where they are: `diagnostics` (Wine channels), `metal` (D3DMetal/Metal logging and switches such as `mtl4-off`),
  `d3dmetal-pso-fix` (the pipeline shim's logs and capability switches), `battlenet-client` (`devtools`).

### Wine DLLs under another name (`wine_dlls:`)
Some files a runtime brings have to be found by Windows programs under another name – Apple's `nvngx-on-metalfx.dll` must be `nvngx.dll` for games' DLSS to reach MetalFX. A feature can do that for its bottles only, without touching the shared engine:
```yaml
wine_dlls:
  - name: nvngx.dll                                                   # the name programs ask for
    from: "{engine}/lib/wine/x86_64-windows/nvngx-on-metalfx.dll"     # the file that has it
    unix: "{engine}/lib/external/libd3dshared.dylib"                  # its Mac part (becomes nvngx.so), if it has one
environment:
  WINEDLLPATH: "{engine}/lib/wine:{mods}/wine-dlls"                   # the engine first, then the bottle's links
```
Before each start Gamey links them into `{mods}/wine-dlls/x86_64-windows` and `x86_64-unix` and removes links no feature asks for any more. Example: `features/metalfx-dlss.yml`.

### Features for one bottle only, and refreshing a bottle
- `gamey bottle feature add <bottle> <feature> [--option x]` switches a feature on for **that bottle only**. It is saved in the bottle's `bottle.yml` (`extra_features`), applied after the recipe (so it wins), and kept across refresh and recreate. Other bottles made from the same recipe don't get it. `gamey bottle feature remove <bottle> <feature>` switches it off again.
- `gamey bottle refresh <bottle>` takes the recipe as it is now (plus the bottle's own features) into the bottle and builds its `native:` libraries. It **keeps the Wine prefix** (installed games), logs and pinned programs, and lists what changed. `recreate` instead wipes the prefix. If a change only applies when Wine is set up (registry, Windows version, runtimes, engine), refresh says to run `gamey bottle init`.

## Patches and engines
Some behaviour (like reading the mouse directly) needs a change inside Wine's source code. Gamey builds the Wine from source, with exactly the patches your features ask for:
- **engine** (`recipes/engines/*.yml`): where the source comes from (`base.url`, pinned with `sha256`), how to build it (`build:` steps) and what it needs installed (`needs:`).
- **patch** (`recipes/patches/*.yml`): one change to the source, pinned by hash: `source: {url or file, sha256, strip}`, which base it is for (`base:`), what it must come `after:` (those are added automatically) and what it `provides:`.
- Same patches + same engine ⇒ same **fingerprint** ⇒ the built Wine is shared by every bottle that needs it. A feature without patches never changes the engine.
- Everything is pinned by hash. If a download no longer matches, Gamey stops and says so.

### Building an engine
`gamey engine build --recipe <recipe>` builds the recipe's engine from source into `<storage>/engines/`. What it does is written in the engine file (`recipes/engines/*.yml`):
- `dependencies:` – tools and libraries to prepare first, in order. `role: tool` runs while building and is installed once, shared by all engines (`gamey engine prepare` installs only these). `role: library` is linked into this engine. Source: `url` + `sha256` (+ `subtree`, the folder inside the archive), or `from_base:` to take it from the engine's own source download.
- `build:` – the steps that build Wine itself. A step is a program (`run:` + `arguments:`) or a small shell `script:`; `arch: x86_64` runs it as an Intel program under Rosetta; `cwd:` is `source` (default) or `build`.
- `environment:` – settings every bottle using this engine starts with (for example where its libraries are).
- Placeholders inside steps: `{source}` `{build}` `{prefix}` (where this dependency installs) `{deps}` `{tools}` `{install}` `{engine}` `{work}` `{home}` `{jobs}` `{sdk}`.
- A step the build has finished is not repeated. Edit a step, a patch or a dependency and Gamey redoes that one and everything after it, keeping the earlier work. `--from <step>` forces a restart from a step, `--clean` starts from nothing, and Ctrl+C stops cleanly so you can continue later.
- The finished engine appears all at once (never half-built). Full logs of every step are in `<storage>/work/<engine>/logs/`.

Handy commands: `gamey recipe inspect <recipe>` (what it adds up to), `gamey engine doctor <engine>` (tools missing for the build), `gamey engine prepare <engine>` (install them into Gamey's own folder), `gamey engine build/status/clean`, `gamey patch check --recipe <recipe>` (do all patches apply?), `gamey patch workspace` / `gamey patch export` (edit a patch with git, then write it back).

## Tests: prove a feature does what it says

A test (`recipes/tests/*.yml`, `kind: test`) measures something inside a bottle and compares **arms**: ways of running,
for example "stock Wine" and "with the mouselook patch". The first arm is the baseline.

```yaml
name: Mouse input
kind: test
program: |                         # the C source text: runs in the bottle (built with the mingw compiler the first time)
  #include <windows.h>
  …
driver: |                          # the Swift source text: runs on the Mac and produces the input
  import Foundation
  …
input: { rate_hz: 1000, seconds: 3, dx: 3 }
runs: 3                            # every arm is run this many times
arms:
  - name: stock
    environment: { WINEMAC_MOUSELOOK: "" }
  - name: mouselook
    environment: { WINEMAC_MOUSELOOK: mouse-probe.exe, WINEMAC_MOUSELOOK_RAW: "0" }
  - name: mouselook-raw
    hardware: true                 # needs a real mouse; skipped by the automatic test
metrics:
  - { name: latency_p50_ms, label: Typical delay, better: lower, unit: ms }
```

Run it: `gamey test run mouse-input --bottle debug-mouse`. Reports are saved in the bottle's `tests/` folder
(`.md` to read, `.yml` for the numbers and the engine fingerprint they were measured on).

How to read a result: **Better / Worse** only appear when the middle value moves by more than 5% *and* every run of one arm
beats every run of the other. Otherwise the answer is "Same – runs overlap, not proven". That is on purpose: a number
that could be luck is not reported as a win.

Known metrics: `delivery_error_pct`, `received_ratio`, `events_per_s`, `interval_p50_ms`, `interval_p99_ms`,
`latency_p50_ms`, `latency_p95_ms`. Limits: the input is *synthetic* (macOS CGEvent), so it reaches Wine's pointer path
but not the raw hardware path of the mouselook patch; and it needs Accessibility permission for your terminal.

**Debug bottles** (`recipes/debug-*.yml`) are small recipes without a game. They build on the same recipes as the
real ones, so they use the same engine and nothing extra is built.

## Games: what people actually install

A **game** (`recipes/games/<name>.yml`, `kind: game`) is the front door. It is what the Library tab shows. It only *points* at things:

```yaml
name: Overwatch 2
kind: game
description: Blizzard's team shooter. Choose where you own it.
icon: https://example.com/overwatch.png     # optional, see below
installs:                       # the first one is the default
  - name: Battle.net
    recipe: overwatch-battlenet
  - name: Steam
    recipe: overwatch-steam
```

Everything else stays where it was: **setups** (`recipes/*.yml`, how a bottle is made) and **building blocks** (features, engines, patches, runtimes, tests). The Recipes tab lists them in that order, each under its own heading. You can still make a bottle straight from a setup (`gamey bottle create <name> --recipe <setup>`, or the Bottles tab). That is meant for developers and debugging.

On the command line: `gamey games` lists games, `gamey install overwatch --via Steam` makes the bottle.

### Icons

Every kind of file may have an `icon:`. Three ways to write it:

| Written as | Means |
|---|---|
| `icon: icons/overwatch.png` | a file next to your recipes (must stay inside the recipes folder) |
| `icon: https://example.com/a.png` | a link. Gamey downloads it once, in the background, and keeps a copy |
| `icon: data:image/png;base64,iVBOR…` | the picture itself, written into the file |

Add `icon_sha256: <hash>` to a link to make sure it still gives the same picture. Pictures are limited to 1 MB (png, jpeg, webp, gif; no svg yet). Without an icon, or if it can't be loaded, Gamey shows a coloured square with the initials.

**Recipes never contain other people's files.** No game images, installers or game files go into the recipe repository, only links and checksums that tell Gamey where to get them and how to check them. That keeps recipes free of licence problems and lets anyone fork and update them.

### Check tests: "does it work here, and what is the evidence?"

A test with `type: check` doesn't compare ways of running. It asks yes/no questions about one bottle and keeps the evidence for every answer. `recipes/tests/metal.yml` is the example: is Apple's D3DMetal imported and unchanged, is it really inside the bottle's Wine and loaded in the running program, does DirectX 11 and 12 start on the GPU, does a drawn colour come back, and do the Metal developer tools work?

```yaml
name: Metal is available and usable
kind: test
type: check
program: |                       # the C source itself: runs inside the bottle
driver: |                        # the Swift source itself: runs on the Mac (optional)
checks:
  - id: d3d11_device
    level: required                # a failure here means "does not work"
  - id: dev_metal_compiler
    level: advisory                # good to know, shown as a warning, never decides the result
```

The result is one of **USABLE** (every required check passed), **NOT USABLE** (one failed) or **NOT PROVEN** (nothing failed, but something required couldn't be measured – Gamey never counts "couldn't look" as a pass). Reports are saved in `<bottle>/tests/` as `.md` and `.yml`.

A check test must be able to say no. The Metal test therefore runs the same program on plain Wine as a control, and reports `TEST INVALID` if even that works. `gamey test run metal --bottle <b> --use-base-engine` is a developer switch that runs the whole thing on a bottle without Metal; it must fail.

A feature can name the tests that prove it (`tests: [metal]`). Then `gamey bottle verify <bottle>` runs them all, and `gamey bottle create <name> --recipe <r> --verify` does it right after the bottle is made. `recipes/debug-metal.yml` is a small bottle with no game, made for exactly this.

## Recipes are self-contained

A recipe is the whole recipe. Anything we own – script commands, test programs – is **text inside the YAML** (a multi-line block, `|`). Nothing lies next to the recipe and `run:`/`program:`/`driver:` never point at a file (that is an error with a fix). Things from the internet are fine, but only as a `download` step with a url and a sha256 – then you can see what comes in and check it. The only files beside recipes are icons.

## Also in recipes
- `registry:` – Windows registry values written when the bottle is created:
  ```yaml
  registry:
    HKCU\Software\Wine\Mac Driver:
      RetinaMode: "Y"                  # text (REG_SZ)
      SomeNumber: { dword: 2 }         # number (REG_DWORD); also { dword: 0x10 }
  ```
  A bare number (`SomeNumber: 2`) is refused – say `{ dword: 2 }` for a number or `"2"` for text, so the type is never a guess.
- `setup:` can **download** a pinned file: `- download: {url: …, sha256: …, as: Setup.exe}`, then `- install_from_file: Setup.exe` (with `arguments:`). `gamey recipe fetch <recipe>` downloads them.
- `{engine}`, `{bottle}`, `{prefix}` and `{mods}` can be used inside settings; Gamey fills in the real folders.

## Renamed settings
Old names still get a friendly message: `includes`→`uses`, `env`→`environment`, `install`→`setup`, `id`→`name`, `type`→`kind`, `variants`→`options`, `launch.target`→`launch.program`, `launch.args`→`launch.arguments`, `scripts.post_prefix/pre_launch/post_exit`→`after_setup/before_launch/after_exit`.
