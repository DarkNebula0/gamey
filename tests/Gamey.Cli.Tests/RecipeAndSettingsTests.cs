using Gamey.Core.Recipes;
using Gamey.Core.Storage;

namespace Gamey.Cli.Tests;

public class RecipeAndSettingsTests : CliTestBase
{
    [Fact]
    public async Task Home_set_keeps_everything_else_that_was_saved()
    {
        var store = new SettingsStore(SettingsDir);
        store.Save(new GameySettings { RecipeSource = "https://example.org/r.git", RecipeBranch = "dev", CodesignIdentity = "Me", ProvisioningProfile = "/p" });
        var folder = Path.Combine(Home, "other");
        await Ok("home", "set", folder);
        var s = store.Load();
        Assert.Equal((folder, "https://example.org/r.git", "dev", "Me", "/p"), (s.Home, s.RecipeSource, s.RecipeBranch, s.CodesignIdentity, s.ProvisioningProfile));
        await Fails("Give the folder", "home", "set");
    }

    [Fact]
    public async Task Recipe_source_is_saved_and_shown()
    {
        await Ok("recipe", "source", "https://example.org/r.git", "--branch", "dev");
        Assert.Contains("https://example.org/r.git, branch dev", (await Ok("recipe", "source")).Out);
    }

    [Fact]
    public async Task Inspect_shows_every_library_a_setup_inserts_and_where_it_comes_from()
    {
        WriteRecipe("both", "name: Both\nuses:\n  - feature: one\n  - feature: two\n");
        foreach (var n in new[] { "one", "two" })
            File.WriteAllText(Path.Combine(Recipes, "features", n + ".yml"), $"name: {n}\nkind: feature\nenvironment:\n  DYLD_INSERT_LIBRARIES: /{n}.dylib\n");
        var r = await Ok("recipe", "inspect", "both");
        Assert.Matches(@"DYLD_INSERT_LIBRARIES\s+/one\.dylib\s+← one\.yml:4", r.Out);
        Assert.Matches(@"DYLD_INSERT_LIBRARIES\s+/two\.dylib\s+← two\.yml:4", r.Out);
        Assert.Contains("●", (await Ok("recipe", "inspect", "both", "--fits")).Out);
    }

    [Fact]
    public async Task Inspect_of_a_broken_recipe_names_the_line_and_fails()
    {
        WriteRecipe("broken", "name: Broken\nuses:\n  - feature: no-such-feature\n");
        var r = await Gamey("recipe", "inspect", "broken");
        Assert.Equal(1, r.Exit);
        Assert.Contains("✖ broken.yml:3", r.Out);
        await Fails("can't be locked", "recipe", "lock", "broken");
    }

    [Fact]
    public async Task Lock_records_the_setup_and_keeps_an_earlier_note()
    {
        await Ok("recipe", "lock", "dmc5-steam", "--note", "plays well");
        await Ok("recipe", "lock", "dmc5-steam");
        Assert.Equal("plays well", RecipeVersions.ReadLock(Recipes, "dmc5-steam").Note);
        Assert.Contains("nothing shared changed since", (await Ok("recipe", "inspect", "dmc5-steam")).Out);
        Assert.Contains("Nothing newer", (await Ok("recipe", "outdated", "dmc5-steam")).Out);
        Assert.Contains("Nothing to bump", (await Ok("recipe", "bump", "dmc5-steam")).Out);
    }

    [Fact]
    public async Task Status_and_impact_in_words_and_markdown()
    {
        Assert.Contains("play-tested", (await Ok("recipe", "status")).Out);
        Assert.StartsWith("| Setup |", (await Ok("recipe", "status", "--md")).Out);
        await Ok("recipe", "impact");
        await Ok("recipe", "impact", "--md");
        Assert.Contains("metal", (await Ok("test", "list")).Out);
    }

    [Fact]
    public async Task Engine_status_says_what_to_build()
    {
        var r = await Gamey("engine", "status", "--recipe", "dmc5-steam");
        Assert.Equal(1, r.Exit);
        Assert.Contains("gamey engine build --recipe dmc5-steam", r.Out);
        WriteRecipe("no-engine", "name: None\n");
        await Fails("doesn't use an engine", "engine", "status", "--recipe", "no-engine");
        await Fails("doesn't use an engine", "patch", "check", "--recipe", "no-engine");
    }

    [Fact]
    public async Task Warmup_status_ensure_and_numbers()
    {
        await Bottle();
        Assert.Contains("no shader warm-up", (await Ok("warmup", "status", "g")).Out);
        Assert.Contains("no shader warm-up", (await Ok("warmup", "ensure", "g")).Out);
        await Ok("warmup", "purge", "g");
        await Fails("--jobs needs a number", "warmup", "run", "g", "--program", "x.exe", "--jobs", "many");
        await Fails("gamey warmup ensure", "warmup", "bogus", "g");
    }

    [Fact]
    public async Task Steam_shows_its_folder_and_stop_without_a_steam_bottle_is_fine()
    {
        Assert.Contains("nothing to close", (await Ok("steam", "stop")).Out);
        Assert.Contains("Shared Steam", (await Ok("steam")).Out);
    }
}
