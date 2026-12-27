namespace Gamey.Cli;

internal static class Usage
{
    public const string Text = """
        Gamey – Wine bottles built from recipes

        Games
          gamey games                                     the games in your library and whether they are installed
          gamey steam [--json]                            the one shared Steam and the games it has downloaded
          gamey steam open [--bottle <b>]                 open Steam itself (store, downloads, settings) in its own 'steam' bottle (made on first use)
          gamey steam stop                                close the management Steam (a game's Steam closes it by itself)
          gamey install <game> [--via <install>]          make a bottle for a game (e.g. --via Steam); the first install is the default

        Where things live
          gamey home show                                 where Gamey keeps bottles, engines and downloads
          gamey home set <folder>                         choose it (e.g. /Volumes/MyDrive/Gamey); checks the drive first
          gamey test list                                 the measurements Gamey can run (recipes/tests)
          gamey test run <test> --bottle <name> [--runs N]   run it in a bottle and show how the arms compare (or, for a check test like "metal", the checklist with evidence)
          gamey run [--env NAME=value] [--debug tag,…] [--try feature:option,…] <bottle> <program.exe> [args]   run a Windows program in a ready bottle
          gamey start <bottle> [program.exe] [--args "…"] [--debug tag,…] [--try feature:option,…] [--no-warmup]   start a program in the background (default: the recipe's own)
                                                      --debug: debug tags for this run only;  --try: a feature option for this run only (-feature:option switches one off)
          gamey programs <bottle>                                     what can be started in a bottle (recipe entry, pinned, installed)
          gamey pin <bottle> <number|name> [--name "…"]               keep a program as a start entry;  gamey unpin <bottle> <name>
          gamey stop <bottle>                                         close everything running in a bottle (and its stray Wine processes)
          gamey stop --all                                            close every running bottle, then sweep stray Wine processes
          gamey ps [--kill] [--dry-run] [--json]                      list Wine processes by bottle; --kill closes the stray ones
          gamey warmup ensure|status|purge <bottle>                    prepare the game's shaders now, show where it stands, or start over (start does it automatically)
          gamey warmup extract <bottle> --data <VFS folder> --game <name> [--blocks a,b]   read the game's shaders into the bottle (once per game version)
          gamey warmup plan <bottle> [--assets <folder>] [--tiers learned,common] [--layouts N]   build the shader warm-up plan
          gamey warmup run <bottle> --program <game.exe> [--jobs N]   compile the plan before the game starts
          gamey gpu-capture <bottle> [--in 20] [--ms 150] [--name black]   record a GPU frame capture (.gputrace for Xcode) of the running game (needs --debug gpu-capture)
          gamey gpu-log [--last 30m] [--raw] [--bottle <name>]        what Apple's D3DMetal reported per game process: failed shaders, unsupported calls (--raw: every distinct message in full; --bottle: also what the pipeline shim logged)

        Recipes
          gamey recipe inspect <recipe> [--fits]          the engine, features, patches and settings a recipe adds up to;
                                                          --fits lists every feature and whether it fits this game (what to reuse)
          gamey recipe lock <setup> [--note "…"]          after play-testing: record what the setup was tested with (recipes/locks/)
          gamey recipe outdated <setup>                   locked / wanted / latest version of every feature
          gamey recipe bump <setup> [<feature>[@<ver>]] [--latest]   move the lock to newer versions (untested until you lock it again)
          gamey recipe impact [<feature>] [--md]          which setups an update of each feature would reach
          gamey recipe status [--md|--json]               which setups are play-tested as they are now, which changed since (and what)
          gamey recipe update                             get the latest recipes into Gamey's own copy (your edits there are kept)
          gamey recipe source [<git url>] [--branch b]    where updates come from, and which recipes are in use
          gamey recipe fetch <recipe>                     download the files its setup needs (e.g. the Battle.net installer), checked by sha256

        Engines (the Wine a recipe needs, built from source plus the patches of its features)
          gamey engine doctor <engine>                    check the tools the build needs
          gamey engine prepare <engine>                   install the missing build tools (bison, mingw…) into Gamey's own toolchains folder
          gamey engine fetch <engine>                     download the source (prints its sha256 to pin)
          gamey engine build --recipe <recipe> | --bottle <bottle> [--jobs N] [--clean] [--force] [--from <step>] [--no-ccache]
                                                          build the recipe's engine; stops and resumes where it left off
          gamey engine status --recipe <recipe>           built? how far did the last build get?
          gamey engine clean <engine>                     delete that engine's work and library folders (not the finished engine)
          gamey patch check --recipe <recipe>             does every patch of this recipe apply, in order?
          gamey patch workspace --recipe <recipe> --out <folder>
                                                          the source + one git commit per patch, for editing
          gamey patch export <patch> --workspace <folder> write your edited commit back as the patch file
          gamey patch edit <patch> [--json]               the Wine source with this patch applied (and the ones it comes after), for editing
          gamey patch save <patch>                        the edits made there become the patch again (diff and sha256 in its YAML)

        Runtimes you bring yourself
          gamey runtime get <runtime> [--version <v>]     opens the download link in your browser (e.g. Apple's D3DMetal), waits for the file, checks and imports it
          gamey runtime import <runtime> <.dmg|folder> [--version <v>]   e.g. Apple's Game Porting Toolkit for d3dmetal

        Bottles
          gamey bottle create <name> --recipe <recipe> [--verify]   make a bottle and set up Wine; --verify then runs the check tests its features come with
          gamey bottle verify <name>                      run the check tests of the bottle's features (e.g. is Metal really usable?)
          gamey bottle list | show <name> | init <name> | setup <name> | recreate <name> | delete <name> [--yes]
          gamey bottle refresh <name>                     take recipe changes into the bottle; keeps the installed programs (recreate wipes them)
          gamey bottle feature add <name> <feature> [--option x]   switch a feature on for this one bottle (other bottles of the recipe stay as they are)
          gamey bottle feature remove <name> <feature>             switch it off again
          gamey bottle debug on|off <name> <tag>…                  debug tags (logging / switches for comparing) for this bottle; any game
          gamey debug list [<bottle>]                              every debug tag; with a bottle: which are on

        Editor
          gamey lsp                                       the language server the VS Code extension talks to (stdin/stdout)
          gamey schema export                             the recipe protocol's keys, values and help texts as JSON
          --json on  games, bottle list, programs <bottle>, debug list [<bottle>], home show, recipe status   the same lists as JSON (for the VS Code side bar)

        Settings through the environment: GAMEY_HOME, GAMEY_RECIPES, GAMEY_WINE (a Wine program to use)
        """;
}
