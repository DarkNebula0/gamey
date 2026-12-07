using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>`scope:` – what a feature, option or patch is for, and the warning when a recipe's game is something else.</summary>
public class ScopeTests
{
    private static readonly string Root = TestPaths.RecipesRoot();

    private static ResolveResult Resolve(string body) =>
        new RecipeResolver(Root).Resolve($"name: Other\nkind: recipe\nengine: cx-wine-26.3\ngame_program: Other.exe\n{body}\n", Path.Combine(Root, "scope-test.yml"));

    private static List<Diagnostic> ScopeWarnings(ResolveResult r) => r.Diagnostics.Where(d => d.Message.Contains("may not fit this game")).ToList();

    [Fact]
    public void A_game_specific_feature_in_another_game_warns_once_and_names_the_programs()
    {
        var r = Resolve("uses:\n  - feature: tenprotect-compat");
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        var d = Assert.Single(ScopeWarnings(r));      // the gate patch says the same; it isn't repeated
        Assert.Equal(Severity.Warning, d.Severity);
        Assert.Contains("Endfield.exe", d.Message);
        Assert.Contains("Other.exe", d.Message);
        Assert.EndsWith("tenprotect-compat.yml", d.File);
    }

    [Fact]
    public void An_option_for_another_directx_warns_only_when_it_is_switched_on()
    {
        Assert.Empty(ScopeWarnings(Resolve("graphics_api: dx11\nuses:\n  - feature: d3dmetal-pso-fix\n    options:\n      - frame-latency")));
        var d = Assert.Single(ScopeWarnings(Resolve("graphics_api: dx11\nuses:\n  - feature: d3dmetal-pso-fix\n    options:\n      - timestamps")));
        Assert.Contains("option d3dmetal-pso-fix:timestamps", d.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("dx12", d.Message);
    }

    [Fact]
    public void Nothing_is_compared_when_the_recipe_doesnt_say()
    {
        // no graphics_api in the recipe: a dx11-only feature isn't flagged
        Assert.Empty(ScopeWarnings(Resolve("uses:\n  - feature: shader-warmup")));
        Assert.Single(ScopeWarnings(Resolve("graphics_api: dx12\nuses:\n  - feature: shader-warmup")));
    }

    [Fact]
    public void Sync_scope_is_checked_against_wine_sync()
    {
        Assert.Empty(ScopeWarnings(Resolve("wine:\n  sync: msync\nuses:\n  - feature: msync-fixes")));
        Assert.Contains("msync", Assert.Single(ScopeWarnings(Resolve("wine:\n  sync: esync\nuses:\n  - feature: msync-fixes"))).Message);
    }

    [Fact]
    public void The_shipped_games_fit_everything_they_use()
    {
        foreach (var setup in new[] { "overwatch-battlenet", "overwatch-steam", "endfield-gryphlink", "endfield-steam" })
        {
            var file = Path.Combine(Root, setup + ".yml");
            Assert.Empty(ScopeWarnings(new RecipeResolver(Root).Resolve(File.ReadAllText(file), file)));
        }
    }

    [Fact]
    public void Feature_fits_list_what_can_be_reused()
    {
        var file = Path.Combine(Root, "overwatch-battlenet.yml");
        var resolver = new RecipeResolver(Root);
        var fits = resolver.FeatureFits(resolver.Resolve(File.ReadAllText(file), file)).ToDictionary(f => f.Name);
        Assert.True(fits["raw-mouse"].Used);
        Assert.Null(fits["msync-fixes"].Mismatch);                 // fits Overwatch too, just not used
        Assert.NotNull(fits["tenprotect-compat"].Mismatch);
        Assert.NotNull(fits["shader-warmup"].Mismatch);             // dx11 only, Overwatch draws dx12
        Assert.Contains(fits["d3dmetal-pso-fix"].Options, o => o.Name == "fix" && o.Mismatch is null);
        Assert.All(fits.Values, f => Assert.NotNull(f.Version));
    }

    [Theory]
    [InlineData("scope:\n  colour: red", "isn't a scope key")]
    [InlineData("scope:\n  game: []", "needs a value")]
    [InlineData("scope: everything", "either  generic")]
    public void Scope_mistakes_are_named(string scope, string expected)
    {
        var problems = new List<(string Message, int Line)>();
        var node = new YamlDotNet.RepresentationModel.YamlStream();
        node.Load(new StringReader(scope));
        FixScope.Parse(((YamlDotNet.RepresentationModel.YamlMappingNode)node.Documents[0].RootNode).Children.Values.First(), problems);
        Assert.Contains(problems, p => p.Message.Contains(expected));
    }

    [Fact]
    public void A_game_recipe_must_say_its_facts_as_names()
    {
        var r = Resolve("graphics_api: directx");
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("isn't a known graphics API"));
        Assert.Equal(["unity"], Resolve("game_engine: unity").GameEngine);
        Assert.Equal(["dx11", "dx12"], Resolve("graphics_api:\n  - dx11\n  - dx12").GraphicsApi);
    }
}
