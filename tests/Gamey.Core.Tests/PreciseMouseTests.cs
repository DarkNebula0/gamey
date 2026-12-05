using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>`precise-mouse`: Recall's second Mac driver patch on top of raw-mouse, switched on per bottle.</summary>
public class PreciseMouseTests
{
    private static readonly string Root = TestPaths.RecipesRoot();

    private static ResolveResult Battlenet(FeatureUse[] extra, params string[] debug)
    {
        var file = Path.Combine(Root, "overwatch-battlenet.yml");
        return new RecipeResolver(Root).Resolve(File.ReadAllText(file), file, extra, debug);
    }

    [Fact]
    public void Precise_mouse_adds_the_activation_patch_after_mouselook_and_sets_recalls_defaults()
    {
        var r = Battlenet([new FeatureUse { Name = "precise-mouse" }]);

        Assert.DoesNotContain(r.Diagnostics, d => d.Severity == Severity.Error);
        var names = r.Patches.Select(p => p.Name).ToList();
        Assert.Equal("wine-winemac-activation", names[^1]);
        Assert.True(names.IndexOf("wine-mouselook") < names.IndexOf("wine-winemac-activation"));
        Assert.True(names.IndexOf("wine-v1-canvas") < names.IndexOf("wine-mouselook"));
        Assert.Equal("precise", r.Get("environment.WINEMAC_INPUT_VARIANT"));
        Assert.Equal("0", r.Get("environment.WINEMAC_MOUSELOOK_RAW_INTERVAL_US"));
        Assert.Equal("Overwatch.exe", r.Get("environment.WINEMAC_MOUSELOOK"));
        Assert.Null(r.Get("environment.WINEMAC_RAW_SOURCE"));
        Assert.Null(r.Get("environment.WINEMAC_APPKIT_UPDATE_CYCLE"));
    }

    [Fact]
    public void Options_switch_on_hid_reading_and_the_appkit_loop_off()
    {
        var r = Battlenet([new FeatureUse { Name = "precise-mouse", Options = ["high-precision", "faster-keys"] }]);

        Assert.Equal("hid", r.Get("environment.WINEMAC_RAW_SOURCE"));
        Assert.Equal("0", r.Get("environment.WINEMAC_APPKIT_UPDATE_CYCLE"));
    }

    [Fact]
    public void Only_the_bottle_with_the_feature_gets_another_engine()
    {
        var plain = Battlenet([]);
        var precise = Battlenet([new FeatureUse { Name = "precise-mouse" }]);

        Assert.DoesNotContain("wine-winemac-activation", plain.Patches.Select(p => p.Name));
        Assert.NotEqual(plain.EngineFingerprint, precise.EngineFingerprint);
    }

    [Fact]
    public void Input_stats_tag_writes_into_the_bottle_logs()
    {
        var r = Battlenet([], "input-stats");

        Assert.Equal("{bottle}/logs/input", r.Get("environment.WINEMAC_INPUT_STATS"));
        Assert.Null(Battlenet([]).Get("environment.WINEMAC_INPUT_STATS"));
    }
}
