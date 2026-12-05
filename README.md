# Gamey

Gamey makes Wine bottles for Windows games on Apple silicon Macs from **recipes**: small YAML files that say which Wine
to build (with which patches), which graphics layer to use, what to install and what to start. Every bottle can switch
features on for itself, and logging or comparison switches can be used for a single run.

- `src/Gamey.Core`: recipes, engine builder, bottles. `src/Gamey.Cli`: the `gamey` command. `src/Gamey.App`: Recipe Studio.
- `recipes/`: setups, features, patches, engines, runtimes, tests and games. They never contain other people's files,
  only links and checksums.

## Build and test

```sh
dotnet build src/Gamey.Cli        # → src/Gamey.Cli/bin/Debug/net11.0/Gamey.Cli
dotnet test                       # includes checks that every recipe resolves and follows the style
brew install ccache               # optional: engine rebuilds in minutes instead of 20+
```

## The commands you need most

```sh
gamey install overwatch --via Battle.net               # make a bottle for a game
gamey engine build --bottle <bottle>                   # build the Wine the bottle needs
gamey start <bottle> [--debug tag,…] [--try feature:option,…]
gamey bottle feature add <bottle> <feature> [--option x]   # this bottle only
gamey debug list <bottle>                              # logging and comparison switches
gamey recipe inspect <recipe>                          # what a recipe adds up to, and where each value comes from
```

`gamey` without arguments lists every command.

## Docs

- [Writing recipes](docs/recipe-schema.md): every key, features, debug tags, options and `--try`
- [Recipe style](docs/recipe-style.md): one look for every file
- [Setting up another game](docs/new-game.md)
- [Engines](docs/engines.md): build order, fingerprint, compiler cache, the Game Mode app
- [D3DMetal logging](docs/d3dmetal-logging.md) and the [pipeline shim](docs/d3dmetal-pso-fix.md)
