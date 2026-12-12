using Gamey.Core.Games;
using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>
/// Locks (recipes/locks/&lt;setup&gt;.yml): a shared feature or patch changed for one game must not reach another game
/// unnoticed. Every shipped setup is locked, and a change to something shared shows up in every game that uses it.
/// </summary>
public class RecipeLockTests : IDisposable
{
    private static readonly string Shipped = TestPaths.RecipesRoot();
    private readonly string _root = Path.Combine(Directory.CreateTempSubdirectory("gamey-lock").FullName, "recipes");

    public RecipeLockTests()
    {
        foreach (var f in Directory.EnumerateFiles(Shipped, "*.yml", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_root, Path.GetRelativePath(Shipped, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
    }

    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_root)!, true);

    private ResolveResult Resolve(string root, string setup, IReadOnlyList<FeatureUse>? extra = null)
    {
        var file = Path.Combine(root, setup + ".yml");
        return new RecipeResolver(root).Resolve(File.ReadAllText(file), file, extra ?? []);
    }

    private void Edit(string rel, string from, string to)
    {
        var file = Path.Combine(_root, rel);
        var text = File.ReadAllText(file);
        Assert.Contains(from, text);
        File.WriteAllText(file, text.Replace(from, to));
    }

    public static IEnumerable<object[]> Setups() =>
        GameDefinition.LoadAll(Shipped).SelectMany(g => g.Installs).Select(i => i.Recipe!)
            .Where(setup => WorkInProgress.ForRecipe(Shipped, setup) is null)   // wip: still being tuned, not play-tested to the end, so not locked yet
            .Distinct().Select(setup => new object[] { setup });

    [Theory]
    [MemberData(nameof(Setups))]
    public void Every_game_setup_is_locked_and_still_uses_what_it_was_tested_with(string setup)
    {
        Assert.True(File.Exists(RecipeLock.PathFor(Shipped, setup)), $"{setup} has no lock. After play-testing it:  gamey recipe lock {setup}");
        var r = Resolve(Shipped, setup);
        Assert.NotNull(r.LockTested);
        Assert.True(r.UntestedChanges.Count == 0,
            $"{setup} changed since it was tested:\n  {string.Join("\n  ", r.UntestedChanges)}\nPlay-test it, then:  gamey recipe lock {setup}");
    }

    [Fact]
    public void A_shared_patch_changed_for_one_game_shows_up_in_every_game_that_uses_it()
    {
        // wine-mouselook (raw-mouse) is used by Overwatch and Endfield alike
        var patch = Path.Combine(_root, "patches", "wine-mouselook.yml");
        var sha = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(patch), "sha256: ([a-f0-9]{64})").Groups[1].Value;
        Edit("patches/wine-mouselook.yml", sha, new string('a', 64));

        foreach (var setup in new[] { "overwatch-battlenet", "endfield-gryphlink" })
        {
            var r = Resolve(_root, setup);
            Assert.Contains(r.UntestedChanges, c => c.Contains("patch wine-mouselook") && c.Contains("without a new version"));
            Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Warning && d.Message.StartsWith(RecipeResolver.LockWarningStart) && d.Message.Contains(setup));
        }
    }

    [Fact]
    public void A_new_version_and_changed_options_are_named()
    {
        Edit("features/msync-fixes.yml", "version: 1", "version: 2");
        Edit("endfield-base.yml", "      - frame-latency   #", "      - timestamps\n      - frame-latency   #");
        var r = Resolve(_root, "endfield-steam");
        Assert.Contains("feature msync-fixes: v1 → v2", r.UntestedChanges);
        Assert.Contains(r.UntestedChanges, c => c.StartsWith("feature d3dmetal-pso-fix: options frame-latency → frame-latency, timestamps"));
        Assert.Empty(Resolve(_root, "overwatch-battlenet").UntestedChanges);    // Overwatch uses neither
    }

    [Fact]
    public void Rewording_comments_descriptions_and_unused_options_is_not_a_change()
    {
        Edit("features/raw-mouse.yml", "description: Reads the mouse", "description: Now reads the mouse");
        Edit("features/raw-mouse.yml", "#  Raw mouse input", "#  Raw mouse input (reworded)");
        Edit("features/d3dmetal-pso-fix.yml", "      GAMEY_PSO_NO_ALIASING: \"1\"", "      GAMEY_PSO_NO_ALIASING: \"2\"");   // an option Endfield doesn't use
        Assert.Empty(Resolve(_root, "endfield-gryphlink").UntestedChanges);
        Assert.Empty(Resolve(_root, "overwatch-battlenet").UntestedChanges);
    }

    [Fact]
    public void A_change_to_shared_native_code_counts()
    {
        Edit("features/d3dmetal-pso-fix.yml", "#include <stdio.h>", "#include <stdio.h>\n      #include <stdlib.h>");
        Assert.Contains(Resolve(_root, "endfield-gryphlink").UntestedChanges, c => c.Contains("feature d3dmetal-pso-fix"));
    }

    [Fact]
    public void A_bottles_own_features_are_not_compared_with_the_lock()
    {
        var r = Resolve(_root, "overwatch-battlenet", [new FeatureUse { Name = "precise-mouse" }]);
        Assert.Empty(r.UntestedChanges);
        Edit("features/game-mode.yml", "version: 1", "version: 2");
        var changed = Resolve(_root, "overwatch-battlenet", [new FeatureUse { Name = "precise-mouse" }]);
        Assert.Equal(["feature game-mode: v1 → v2"], changed.UntestedChanges);
    }

    private ResolveResult ResolveWithRetina(string pin)
    {
        var features = Path.Combine(_root, "features");
        File.Copy(Path.Combine(features, "retina.yml"), Path.Combine(features, "retina@1.yml"));
        Edit("features/retina.yml", "version: 1", "version: 2");
        var file = Path.Combine(_root, "overwatch-battlenet.yml");
        var text = File.ReadAllText(file).Replace("  - feature: retina\n", "  - feature: retina\n" + pin);
        return new RecipeResolver(_root).Resolve(text, file);
    }

    [Fact]
    public void A_recipe_can_stay_on_an_older_version_of_a_feature()
    {
        var r = ResolveWithRetina("    version: 1\n");
        Assert.DoesNotContain(r.Diagnostics, d => d.Severity == Severity.Error);
        Assert.Equal(1, RecipeLock.Take(r).Features["retina"].Version);
        var newest = ResolveWithRetinaNewest();
        Assert.Equal(2, RecipeLock.Take(newest).Features["retina"].Version);
    }

    private ResolveResult ResolveWithRetinaNewest()
    {
        var file = Path.Combine(_root, "overwatch-battlenet.yml");
        return new RecipeResolver(_root).Resolve(File.ReadAllText(file), file);
    }

    [Fact]
    public void A_version_a_feature_does_not_have_is_an_error()
    {
        var r = ResolveWithRetina("    version: 7\n");
        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains("no version 7"));
    }

    [Fact]
    public void A_tag_that_no_longer_matches_is_an_error()
    {
        var ok = ResolveWithRetina("    version: 1\n");
        var tag = RecipeLock.Take(ok).Features["retina"].Hash;
        var file = Path.Combine(_root, "overwatch-battlenet.yml");
        var bad = new RecipeResolver(_root).Resolve(File.ReadAllText(file).Replace("  - feature: retina\n", $"  - feature: retina\n    version: 1\n    tag: {tag}0\n"), file);
        Assert.Contains(bad.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains("not the one tagged"));
        var right = new RecipeResolver(_root).Resolve(File.ReadAllText(file).Replace("  - feature: retina\n", $"  - feature: retina\n    version: 1\n    tag: {tag}\n"), file);
        Assert.DoesNotContain(right.Diagnostics, d => d.Severity == Severity.Error);
    }

    [Fact]
    public void A_lock_opened_on_its_own_points_at_the_line_that_changed()
    {
        Edit("features/retina.yml", "version: 1", "version: 3");
        var lockFile = RecipeLock.PathFor(_root, "overwatch-battlenet");
        var r = new RecipeResolver(_root).Resolve(File.ReadAllText(lockFile), lockFile);
        var d = Assert.Single(r.Diagnostics);
        Assert.Contains("feature retina: v1 → v3", d.Message);
        Assert.StartsWith("  - feature: retina", File.ReadAllLines(lockFile)[d.Line - 1]);
    }

    [Fact]
    public void Writing_and_reading_a_lock_gives_the_same_snapshot()
    {
        var r = Resolve(_root, "endfield-gryphlink");
        var snapshot = RecipeLock.Take(r);
        var text = RecipeLock.Write("endfield-gryphlink", snapshot, "2026-12-06", "a \"quoted\" note");
        var read = RecipeLock.Read(text, out var problem);
        Assert.Null(problem);
        Assert.Equal("a \"quoted\" note", read!.Note);
        Assert.Empty(RecipeLock.Compare(read.Snapshot, snapshot));
        Assert.Contains("frame-latency", snapshot.Features["d3dmetal-pso-fix"].Options);
        Assert.Equal(1, snapshot.Patches["wine-msync-waitall-rollback"].Version);
    }
}
