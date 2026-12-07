using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>The command-q feature: always in the engine, off until a bottle switches it on.</summary>
public class CommandQTests
{
    private static readonly string Root = TestPaths.RecipesRoot();

    private static ResolveResult Resolve(string options) =>
        new RecipeResolver(Root).Resolve(
            "name: Q\nkind: recipe\nengine: cx-wine-26.3\ngame_program: Shooter.exe\nuses:\n  - feature: command-q\n" + options,
            Path.Combine(Root, "command-q-test.yml"));

    [Fact]
    public void Off_by_default_but_the_patch_is_always_there()
    {
        var r = Resolve("");
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        Assert.Contains(r.Patches, p => p.Name == "wine-winemac-command-q");
        Assert.Null(r.Get("environment.WINEMAC_COMMAND_Q"));
        Assert.Null(r.Get("environment.WINEMAC_COMMAND_Q_EXCEPT"));
        Assert.Null(r.Get("environment.WINEMAC_COMMAND_Q_FORCE"));
    }

    [Fact]
    public void On_quits_everything_and_not_in_game_leaves_the_game_out()
    {
        var on = Resolve("    options: [on]\n");
        Assert.Equal("1", on.Get("environment.WINEMAC_COMMAND_Q"));
        Assert.Equal("1", on.Get("environment.WINEMAC_COMMAND_Q_FORCE"));   // launchers that refuse (tray) still quit
        Assert.Null(on.Get("environment.WINEMAC_COMMAND_Q_EXCEPT"));

        var shooter = Resolve("    options: [on, not-in-game]\n");
        Assert.Equal("1", shooter.Get("environment.WINEMAC_COMMAND_Q"));
        Assert.Equal("Shooter.exe", shooter.Get("environment.WINEMAC_COMMAND_Q_EXCEPT"));
    }

    [Theory]
    [InlineData("overwatch-battlenet.yml")]
    [InlineData("endfield-gryphlink.yml")]
    [InlineData("petitplanet-hoyoplay.yml")]
    public void Every_game_carries_it_switched_off(string recipe)
    {
        var file = Path.Combine(Root, recipe);
        var r = new RecipeResolver(Root).Resolve(File.ReadAllText(file), file);
        Assert.Contains(r.Patches, p => p.Name == "wine-winemac-command-q");
        Assert.Null(r.Get("environment.WINEMAC_COMMAND_Q"));
    }
}
