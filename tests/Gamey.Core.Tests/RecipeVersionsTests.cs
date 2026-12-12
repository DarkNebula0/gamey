using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>`recipe outdated`, `bump` and `impact`, on a copy of the shipped recipes: retina 1.0 is locked, 1.2 is the current file.</summary>
public class RecipeVersionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Directory.CreateTempSubdirectory("gamey-versions").FullName, "recipes");

    public RecipeVersionsTests()
    {
        foreach (var f in Directory.EnumerateFiles(TestPaths.RecipesRoot(), "*.yml", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_root, Path.GetRelativePath(TestPaths.RecipesRoot(), f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        var features = Path.Combine(_root, "features");
        File.Copy(Path.Combine(features, "retina.yml"), Path.Combine(features, "retina@1.0.yml"));
        var current = Path.Combine(features, "retina.yml");
        File.WriteAllText(current, File.ReadAllText(current).Replace("version: 1", "version: 1.2"));
    }

    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_root)!, true);

    private const string Setup = "overwatch-battlenet";

    [Fact]
    public void Outdated_shows_locked_wanted_and_latest()
    {
        var row = RecipeVersions.Outdated(_root, Setup).Single(r => r.Name == "retina");
        Assert.Equal(new FixVersion(1, 0), row.Locked);
        Assert.Equal(new FixVersion(1, 2), row.Wanted);
        Assert.Equal(new FixVersion(1, 2), row.Latest);
        Assert.True(row.Behind);
        Assert.False(RecipeVersions.Outdated(_root, Setup).Single(r => r.Name == "metal").Behind);
    }

    [Fact]
    public void A_newer_major_outside_the_recipes_range_is_latest_but_not_wanted()
    {
        var file = Path.Combine(_root, Setup + ".yml");
        File.WriteAllText(file, File.ReadAllText(file).Replace("  - feature: retina\n", "  - feature: retina\n    version: ^1\n"));
        var features = Path.Combine(_root, "features");
        File.WriteAllText(Path.Combine(features, "retina@2.0.yml"), File.ReadAllText(Path.Combine(features, "retina.yml")).Replace("version: 1.2", "version: 2.0"));
        var row = RecipeVersions.Outdated(_root, Setup).Single(r => r.Name == "retina");
        Assert.Equal(new FixVersion(1, 2), row.Wanted);
        Assert.Equal(new FixVersion(2, 0), row.Latest);
        Assert.True(row.BlockedByRange);
    }

    [Fact]
    public void Bump_moves_the_lock_and_marks_it_untested()
    {
        var moves = RecipeVersions.Bump(_root, Setup, "retina", null, latest: false);
        Assert.Equal(["retina 1.0 → 1.2"], moves);
        var lockFile = RecipeVersions.ReadLock(_root, Setup);
        Assert.Equal(new FixVersion(1, 2), lockFile.Snapshot.Features["retina"].Version);
        Assert.Equal("bumped (untested)", lockFile.Tested);
        Assert.Contains("retina 1.0 → 1.2", lockFile.Note);
        var file = Path.Combine(_root, Setup + ".yml");
        var resolved = new RecipeResolver(_root).Resolve(File.ReadAllText(file), file);
        Assert.Equal(new FixVersion(1, 2), RecipeLock.Take(resolved).Features["retina"].Version);   // the lock now decides 1.2
        Assert.Empty(RecipeVersions.Bump(_root, Setup, "retina", null, latest: false));            // nothing newer is left
    }

    [Fact]
    public void Bump_can_name_a_version_and_refuses_a_feature_the_setup_does_not_use()
    {
        var features = Path.Combine(_root, "features");
        File.WriteAllText(Path.Combine(features, "retina@1.1.yml"), File.ReadAllText(Path.Combine(features, "retina.yml")).Replace("version: 1.2", "version: 1.1"));
        Assert.Equal(["retina 1.0 → 1.1"], RecipeVersions.Bump(_root, Setup, "retina", new FixVersion(1, 1), latest: false));
        Assert.Throws<InvalidOperationException>(() => RecipeVersions.Bump(_root, Setup, "no-such-feature", null, latest: false));
    }

    [Fact]
    public void Impact_lists_the_setups_a_newer_version_would_reach()
    {
        var item = Assert.Single(RecipeVersions.Impact(_root, "retina"));
        Assert.Equal(new FixVersion(1, 0), item.From);
        Assert.Equal(new FixVersion(1, 2), item.To);
        Assert.False(item.Major);
        Assert.Contains(Setup, item.Setups);
        Assert.Empty(RecipeVersions.Impact(_root, "metal"));
    }

    [Fact]
    public void Impact_marks_a_major_step_and_a_change_without_a_new_version()
    {
        var features = Path.Combine(_root, "features");
        File.WriteAllText(Path.Combine(features, "retina.yml"), File.ReadAllText(Path.Combine(features, "retina.yml")).Replace("version: 1.2", "version: 2.0"));
        Assert.True(Assert.Single(RecipeVersions.Impact(_root, "retina")).Major);

        var metal = Path.Combine(features, "metal.yml");   // same version, new content (a reworded description wouldn't count)
        File.WriteAllText(metal, File.ReadAllText(metal).Replace("\nenvironment:\n", "\nenvironment:\n  GAMEY_TEST_NEW: \"1\"\n"));
        Assert.Contains(RecipeVersions.Impact(_root, "metal"), i => i.ContentChangedWithoutBump);
    }
}
