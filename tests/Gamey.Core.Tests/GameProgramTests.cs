using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>`game_program` in a recipe, `{game_program}` in generic features.</summary>
public class GameProgramTests
{
    private static readonly string Root = TestPaths.RecipesRoot();

    private static ResolveResult Resolve(string text) =>
        new RecipeResolver(Root).Resolve(text, Path.Combine(Root, "game-program-test.yml"));

    [Fact]
    public void The_game_recipe_names_the_program_once_and_generic_features_use_it()
    {
        var file = Path.Combine(Root, "overwatch-battlenet.yml");
        var r = new RecipeResolver(Root).Resolve(File.ReadAllText(file), file);

        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        Assert.Equal("Overwatch.exe", r.GameProgram);
        Assert.Equal("Overwatch.exe", r.Get("environment.WINE_GAME_MODE"));
        Assert.Equal("Overwatch.exe", r.Get("environment.WINEMAC_MOUSELOOK"));
    }

    [Fact]
    public void Another_game_only_changes_one_line()
    {
        var r = Resolve("name: Other\nkind: recipe\nengine: cx-wine-26.3\ngame_program: Diablo IV.exe\nuses:\n  - feature: game-mode\n  - feature: raw-mouse\n");

        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        Assert.Equal("Diablo IV.exe", r.Get("environment.WINE_GAME_MODE"));
        Assert.Equal("Diablo IV.exe", r.Get("environment.WINEMAC_MOUSELOOK"));
    }

    [Fact]
    public void A_feature_that_needs_it_in_a_recipe_without_it_is_an_error()
    {
        var r = Resolve("name: Other\nkind: recipe\nengine: cx-wine-26.3\nuses:\n  - feature: game-mode\n");

        var d = Assert.Single(r.Diagnostics, d => d.Severity == Severity.Error);
        Assert.Contains("{game_program}", d.Message);
        Assert.Contains("game_program: Overwatch.exe", d.Hint);
    }

    [Theory]
    [InlineData("Overwatch")]
    [InlineData(@"C:\Games\Overwatch.exe")]
    public void It_is_a_plain_exe_file_name(string value)
    {
        var r = Resolve($"name: Other\nkind: recipe\ngame_program: '{value}'\n");
        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains("game_program"));
    }
}
