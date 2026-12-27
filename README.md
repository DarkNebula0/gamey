# Gamey

Gamey makes Wine bottles for Windows games on Apple silicon Macs from **recipes**: small YAML files that say which Wine
to build (with which patches), which graphics layer to use, what to install and what to start. Every bottle can switch
features on for itself, and logging or comparison switches can be used for a single run.

- `src/Gamey.Core`: recipes, engine builder, bottles. `src/Gamey.Cli`: the `gamey` command. `src/Gamey.App`: Recipe Studio.
- `recipes/`: setups, features, patches, engines, runtimes, tests and games. They never contain other people's files,
  only links and checksums.

## For players

You need an Apple Silicon Mac with macOS 15 or newer, and a free Apple Developer account (for Apple's graphics
translation layer, below).

1. Download `Gamey-<version>.zip`, unzip it and move **Gamey.app** to Applications. The first time, open it with
   right-click › Open (the app isn't notarized yet).
2. **First start:** Gamey asks where to keep the games. Games, their Wine engine and downloads are big (Arknights: Endfield
   is about 130 GB, the engine more than 10 GB), so pick a drive with room; an external one formatted as APFS is fine.
   Gamey makes a folder called Gamey there. Changing it later: Bottles tab.
3. Pick your game in the Library and press **Install**. The button then walks you through what is missing, one step at a
   time: **Get D3DMetal** (opens Apple's download page for the Game Porting Toolkit 4.0 beta 3; sign in, download, and
   Gamey picks the file up from your Downloads folder), **Build engine** (for Apple's Command Line Tools and Rosetta it shows
   a button that opens macOS's own installer; the rest Gamey does itself; the first build takes 20 to 40 minutes and can be
   stopped and continued), then **Run installer** (the game's own installer or launcher opens in a window).
4. **Play.** For games with a shader warm-up (Arknights: Endfield, Petit Planet) the first start prepares the game's shaders first: a bar
   shows the progress, it takes about 10 minutes once and you can Skip it. See [docs/shader-warmup.md](docs/shader-warmup.md).

## Make the app

```sh
scripts/package-mac.sh [version]   # → dist/Gamey.app (app + `gamey` command line + recipe snapshot), dist/Gamey-<version>.zip
```

Recipes come from, in this order: `GAMEY_RECIPES`; a checkout next to the program (this repository); Gamey's own
git copy in `~/Library/Application Support/Gamey/recipes-repo` (made by "Update recipes", source set with
`gamey recipe source <git url>` or in the Bottles tab); the snapshot inside Gamey.app. Your own folders are never
changed; in Gamey's copy your edits survive updates, and you can turn them into a pull request from that folder.

## Build and test

```sh
dotnet build src/Gamey.Cli        # → src/Gamey.Cli/bin/Debug/net11.0/Gamey.Cli
dotnet test                       # includes checks that every recipe resolves and follows the style
```

## The commands you need most

```sh
gamey install overwatch --via Battle.net               # make a bottle for a game
gamey install endfield --via GRYPHLINK                # Arknights: Endfield through Gryphline's launcher
gamey install petitplanet                           # Petit Planet through HoYoverse's HoYoPlay launcher
gamey engine build --bottle <bottle>                   # build the Wine the bottle needs
gamey start <bottle> [--debug tag,…] [--try feature:option,…]
gamey bottle feature add <bottle> <feature> [--option x]   # this bottle only
gamey debug list <bottle>                              # logging and comparison switches
gamey recipe inspect <recipe>                          # what a recipe adds up to, and where each value comes from
```

`gamey` alone shows how to begin, `gamey help <command>` explains one command with examples, `gamey help all` lists them all.
The texts are in `src/Gamey.Cli/Help/HelpCatalog.cs`; a new command or option goes there too (a test checks it).

## Docs

- [Recipe protocol](docs/protocol.md): the versioned reference of every key
- [VS Code extension](vscode-gamey/README.md): completion, linked features, Gamey's checks and compiled code blocks while you write recipes
- [Writing recipes](docs/recipe-schema.md): every key, features, debug tags, options and `--try`
- [Recipe style](docs/recipe-style.md): one look for every file
- [Setting up another game](docs/new-game.md)
- [Shader warm-up](docs/shader-warmup.md): pipelines built before the game starts, from its own shader files
- [Engines](docs/engines.md): build order, fingerprint, compiler cache, the Game Mode app
- [D3DMetal logging](docs/d3dmetal-logging.md) and the [pipeline shim](docs/d3dmetal-pso-fix.md)
