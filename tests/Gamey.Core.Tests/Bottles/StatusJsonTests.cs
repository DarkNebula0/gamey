using System.Text.Json.Nodes;
using Gamey.Core.Bottles;
using Gamey.Core.Games;
using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

/// <summary>`--json` output for the VS Code side bar, and how Gamey tells that a bottle's Wine is running.</summary>
public class StatusJsonTests
{
    [Fact]
    public void A_bottle_runs_while_a_wineserver_works_in_its_server_folder()
    {
        Assert.Equal("server-100001d-14f9764", RunningBottles.ServerDirName(0x100001d, 0x14f9764));
        var live = new HashSet<string> { RunningBottles.ServerDirName(1, 3) };
        var running = RunningBottles.Running([("old", (1UL, 2UL)), ("on", (1UL, 3UL)), ("no-prefix", null)], live);
        Assert.Equal(["on"], running);
    }

    private static Bottle FakeBottle(string slug, string? game = null)
    {
        var config = new BottleConfig { Name = slug, Slug = slug, Recipe = "overwatch-battlenet", Game = game, Status = BottleStatus.Ready };
        config.Settings.Features.Add(new FeatureUse { Name = "metal", Options = ["hud"] });
        config.Settings.Engine = "cx-wine-26.3";
        config.Settings.EngineFingerprint = new string('a', 64);
        config.DebugTags.Add("caps");
        return new Bottle(new BottleLayout("/nowhere/bottles/" + slug), config, null);
    }

    [Fact]
    public void Bottles_carry_status_running_engine_and_tags()
    {
        var json = StatusJson.Bottles([FakeBottle("ow", "overwatch")], new HashSet<string> { "ow" }, "/nowhere");
        var b = json[0]!;
        Assert.Equal("ow", (string?)b["slug"]);
        Assert.Equal("ready", (string?)b["status"]);
        Assert.True((bool)b["running"]!);
        Assert.Equal("cx-wine-26.3", (string?)b["engine"]);
        Assert.False((bool)b["engine_built"]!);
        Assert.Equal("metal", (string?)b["features"]![0]!["name"]);
        Assert.Equal("caps", (string?)b["debug_tags"]![0]);
    }

    [Fact]
    public void Games_say_whether_they_are_installed_and_by_which_bottles()
    {
        var root = TestPaths.RecipesRoot();
        var games = GameDefinition.LoadAll(root);
        var json = StatusJson.Games(games, [FakeBottle("ow", "overwatch")], root);
        var ow = json.Single(g => (string?)g!["id"] == "overwatch")!;
        Assert.True((bool)ow["installed"]!);
        Assert.Equal("ow", (string?)ow["bottles"]![0]);
        Assert.NotEmpty(ow["installs"]!.AsArray());
        Assert.Contains(json, g => !(bool)g!["installed"]!);
    }

    [Fact]
    public void Each_install_carries_its_setups_playtest_state()
    {
        var root = TestPaths.RecipesRoot();
        var json = StatusJson.Games(GameDefinition.LoadAll(root), [], root);
        JsonNode Install(string game) => json.Single(g => (string?)g!["id"] == game)!["installs"]!.AsArray()[0]!["playtest"]!;

        var ow = Install("overwatch");
        Assert.Contains((string?)ow["state"], new[] { "tested", "changed_since_tested", "bumped_untested" });   // locked; whether it is current changes with the recipes
        Assert.NotNull(ow["changes"]);
        var cs2 = Install("cs2");
        Assert.Equal("not_locked", (string?)cs2["state"]);
        Assert.True((bool)cs2["wip"]!);
    }

    [Fact]
    public void Recipe_status_json_lists_every_setup_with_its_state()
    {
        var root = TestPaths.RecipesRoot();
        var json = StatusJson.RecipeStatus(RecipeVersions.Status(root));
        var item = json.Single(s => (string?)s!["setup"] == "overwatch-battlenet")!;
        Assert.Equal("Overwatch 2", (string?)item["game"]);
        Assert.Equal((string?)item["state"] == "bumped_untested", item["tested"] is null);   // a date once it was played
        Assert.DoesNotContain(json, s => (string?)s!["state"] == "broken");
    }

    [Fact]
    public void Debug_tags_written_without_their_feature_count_as_on()
    {
        var catalog = new RecipeResolver(TestPaths.RecipesRoot()).DebugCatalog();
        var caps = catalog.First(t => t.Tag == "caps");
        var json = StatusJson.DebugTags(catalog, FakeBottle("ow"));
        Assert.True((bool)json.Single(t => (string?)t!["name"] == caps.FullName)!["on"]!);
    }
}
