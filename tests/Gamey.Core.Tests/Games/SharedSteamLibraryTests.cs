using Gamey.Core.Bottles;
using Gamey.Core.Games;
using Xunit;

namespace Gamey.Core.Tests.Games;

/// <summary>Steam games live once in the shared Steam; a bottle made from a game's setup belongs to that game.</summary>
public class SharedSteamLibraryTests
{
    private static Bottle Bottle(string slug, string recipe, string? game = null) =>
        new(new BottleLayout("/nowhere/" + slug), new BottleConfig { Slug = slug, Name = slug, Recipe = recipe, Game = game, Status = BottleStatus.Ready }, null);

    [Fact]
    public void A_bottle_made_from_a_games_setup_belongs_to_the_game()
    {
        var game = new GameDefinition { Id = "cs2", Installs = [new GameInstall { Name = "Steam", Recipe = "cs2-steam" }] };
        var all = new[] { Bottle("cs2", "cs2-steam"), Bottle("old", "cs2-steam", "CounterStrike"), Bottle("other", "overwatch-steam"), Bottle("lib", "x", "cs2") };
        Assert.Equal(["cs2", "old", "lib"], Library.BottlesOf(game, all).Select(b => b.Slug));
        Assert.Equal("Ready", Library.StateOf(game, all));
    }

    [Fact]
    public void Appmanifests_say_which_games_steam_has_downloaded()
    {
        var app = SteamApps.Parse("\"AppState\"\n{\n\t\"appid\"\t\t\"730\"\n\t\"name\"\t\t\"Counter-Strike 2\"\n\t\"StateFlags\"\t\t\"4\"\n\t\"installdir\"\t\t\"Counter-Strike Global Offensive\"\n\t\"SizeOnDisk\"\t\t\"71749032983\"\n}\n")!;
        Assert.Equal(("730", "Counter-Strike 2", true, 71749032983L), (app.AppId, app.Name, app.Installed, app.SizeOnDisk));
        Assert.False(SteamApps.Parse("\"appid\" \"1\"\n\"StateFlags\" \"1026\"\n")!.Installed);   // update required + downloading
    }

    [Fact]
    public void The_app_a_setup_starts_comes_from_applaunch()
    {
        Assert.Equal("730", SteamApps.AppIdOf(["-silent", "-applaunch", "730", "-dx11"]));
        Assert.Null(SteamApps.AppIdOf(["--lang=enUS"]));
    }

    [Fact]
    public void A_game_in_the_shared_steam_without_a_bottle_needs_only_a_bottle()
    {
        var home = Directory.CreateTempSubdirectory("gamey-steam").FullName;
        try
        {
            var apps = Directory.CreateDirectory(Path.Combine(SharedSteam.Dir(home), "steamapps")).FullName;
            File.WriteAllText(Path.Combine(apps, "appmanifest_730.acf"), "\"appid\" \"730\"\n\"name\" \"Counter-Strike 2\"\n\"StateFlags\" \"4\"\n");
            var root = TestPaths.RecipesRoot();
            var cs2 = GameDefinition.LoadAll(root).Single(g => g.Id == "cs2");
            var states = Library.InstallStates(cs2, [], root, home);
            var steam = Assert.Single(states);
            Assert.True(steam.UsesSharedSteam);
            Assert.Equal("730", steam.SteamAppId);
            Assert.True(steam.InSharedSteam);
            Assert.Equal("In Steam · needs a bottle", Library.StateOf(cs2, [], states));
        }
        finally { Directory.Delete(home, true); }
    }
}
