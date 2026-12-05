using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>`battlenet-services`: Recall's service-security patch, switched on per bottle.</summary>
public class BattlenetServicesTests
{
    private static readonly string Root = TestPaths.RecipesRoot();

    private static ResolveResult Battlenet(params FeatureUse[] extra)
    {
        var file = Path.Combine(Root, "overwatch-battlenet.yml");
        return new RecipeResolver(Root).Resolve(File.ReadAllText(file), file, extra, []);
    }

    [Fact]
    public void The_feature_adds_the_service_patch_and_only_that_bottle_gets_another_engine()
    {
        var plain = Battlenet();
        var fixedUp = Battlenet(new FeatureUse { Name = "battlenet-services" });

        Assert.DoesNotContain(fixedUp.Diagnostics, d => d.Severity == Severity.Error);
        Assert.Contains("wine-service-security", fixedUp.Patches.Select(p => p.Name));
        Assert.DoesNotContain("wine-service-security", plain.Patches.Select(p => p.Name));
        Assert.NotEqual(plain.EngineFingerprint, fixedUp.EngineFingerprint);
    }

    [Fact]
    public void The_feature_has_battlenet_skip_its_folder_permission_check()
    {
        Assert.Equal("1", Battlenet(new FeatureUse { Name = "battlenet-services" }).Get("environment.CX_HACK_FILESYSTEM_TYPE"));
        Assert.Null(Battlenet().Get("environment.CX_HACK_FILESYSTEM_TYPE"));
    }

    [Fact]
    public void It_combines_with_precise_mouse()
    {
        var r = Battlenet(new FeatureUse { Name = "precise-mouse" }, new FeatureUse { Name = "battlenet-services" });

        Assert.DoesNotContain(r.Diagnostics, d => d.Severity == Severity.Error);
        Assert.Contains("wine-winemac-activation", r.Patches.Select(p => p.Name));
        Assert.Contains("wine-service-security", r.Patches.Select(p => p.Name));
    }
}
