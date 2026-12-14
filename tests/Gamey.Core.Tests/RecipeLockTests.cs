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
        // The tests below change one thing and look for exactly that change, so the copy starts from fresh locks. Whether the
        // shipped locks are current is Every_game_setup_is_locked_and_still_uses_what_it_was_tested_with's question.
        foreach (var lockFile in Directory.EnumerateFiles(Path.Combine(_root, RecipeLock.Folder), "*.yml"))
        {
            var setup = Path.GetFileNameWithoutExtension(lockFile);
            var r = Resolve(_root, setup);
            Assert.False(r.HasErrors, $"{setup} doesn't resolve: {string.Join("; ", r.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Message))}");
            File.WriteAllText(lockFile, RecipeLock.Write(setup, RecipeLock.Take(r), "2026-12-12", null));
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

    /// <summary>
    /// Whether a shipped setup is play-tested as it is now isn't a test failure: `gamey recipe status` lists it. What must
    /// hold is that every setup can be listed, none is broken, and only work-in-progress setups go without a lock.
    /// </summary>
    [Fact]
    public void The_status_list_covers_every_game_setup_and_none_is_broken()
    {
        var status = RecipeVersions.Status(Shipped);
        var listed = GameDefinition.LoadAll(Shipped).SelectMany(g => g.Installs).Select(i => i.Recipe!).Distinct();
        Assert.All(listed, setup => Assert.Contains(status, s => s.Setup == setup));
        Assert.All(status, s => Assert.True(s.State != PlaytestState.Broken, $"{s.Setup}: {string.Join("; ", s.Problems)}"));
        Assert.All(status.Where(s => s.State == PlaytestState.NotLocked), s => Assert.True(s.IsWip, $"{s.Setup} has no lock. After play-testing it:  gamey recipe lock {s.Setup}"));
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
    public void A_new_version_waits_for_the_lock_and_changed_options_are_named()
    {
        // msync-fixes 1.0 is kept as msync-fixes@1.0.yml and the current file becomes 2.0: the lock keeps 1.0 until bumped
        File.Copy(Path.Combine(_root, "features", "msync-fixes.yml"), Path.Combine(_root, "features", "msync-fixes@1.0.yml"));
        Edit("features/msync-fixes.yml", "version: 1", "version: 2");
        Edit("endfield-base.yml", "      - frame-latency   #", "      - timestamps\n      - frame-latency   #");
        var r = Resolve(_root, "endfield-steam");
        Assert.DoesNotContain(r.UntestedChanges, c => c.Contains("msync-fixes"));
        Assert.Contains(r.UntestedChanges, c => c.StartsWith("feature d3dmetal-pso-fix: options frame-latency → frame-latency, timestamps"));

        var file = Path.Combine(_root, "endfield-steam.yml");
        var update = new RecipeResolver(_root) { IgnoreLock = true }.Resolve(File.ReadAllText(file), file);
        Assert.Contains("feature msync-fixes: 1.0 → 2.0", update.UntestedChanges);
        Assert.Empty(Resolve(_root, "overwatch-battlenet").UntestedChanges);    // Overwatch uses neither
    }

    [Fact]
    public void A_new_version_without_the_old_file_kept_is_an_error_while_the_lock_names_it()
    {
        Edit("features/msync-fixes.yml", "version: 1", "version: 2");
        var r = Resolve(_root, "endfield-steam");
        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains("msync-fixes is locked at 1.0, but there is no file"));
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
        Edit("features/d3dmetal-pso-fix@1.0.yml", "#include <stdio.h>", "#include <stdio.h>\n      #include <stdlib.h>");
        Assert.Contains(Resolve(_root, "endfield-gryphlink").UntestedChanges, c => c.Contains("feature d3dmetal-pso-fix"));
    }

    [Fact]
    public void A_bottles_own_features_are_not_compared_with_the_lock()
    {
        var r = Resolve(_root, "overwatch-battlenet", [new FeatureUse { Name = "precise-mouse" }]);
        Assert.Empty(r.UntestedChanges);
        Edit("features/game-mode.yml", "  WINE_GAME_MODE: \"{game_program}\"", "  WINE_GAME_MODE: \"{game_program}\"\n  GAMEY_TEST_NEW: \"1\"");
        var changed = Resolve(_root, "overwatch-battlenet", [new FeatureUse { Name = "precise-mouse" }]);
        Assert.Equal(["feature game-mode: changed without a new version (still 1.0)"], changed.UntestedChanges);
    }

    /// <summary>retina 1.0 is kept as retina@1.0.yml, the current file becomes 1.2 (a newer 1.x) and a 2.0 sits beside them.</summary>
    private int Versions(string range, params string[] extraVersions)
    {
        var features = Path.Combine(_root, "features");
        File.Copy(Path.Combine(features, "retina.yml"), Path.Combine(features, "retina@1.0.yml"));
        foreach (var v in extraVersions)
        {
            var text = File.ReadAllText(Path.Combine(features, "retina.yml")).Replace("version: 1", $"version: {v}");
            File.WriteAllText(Path.Combine(features, $"retina@{v}.yml"), text);
        }
        Edit("features/retina.yml", "version: 1", "version: 1.2");
        File.Delete(RecipeLock.PathFor(_root, "overwatch-battlenet"));   // ranges are what decides without a lock
        var file = Path.Combine(_root, "overwatch-battlenet.yml");
        var line = range.Length == 0 ? "" : $"    version: {range}\n";
        var r = new RecipeResolver(_root).Resolve(File.ReadAllText(file).Replace("  - feature: retina\n", "  - feature: retina\n" + line), file);
        _last = r;
        return r.HasErrors ? -1 : RecipeLock.Take(r).Features["retina"].Version.Major * 100 + RecipeLock.Take(r).Features["retina"].Version.Minor;
    }

    private ResolveResult? _last;

    [Fact]
    public void Without_a_range_the_newest_version_is_used() => Assert.Equal(102, Versions(""));

    [Fact]
    public void A_caret_range_takes_the_newest_of_the_same_major() => Assert.Equal(102, Versions("^1", "2.0"));

    [Fact]
    public void An_exact_version_stays_on_the_older_variant() => Assert.Equal(100, Versions("1.0"));

    [Fact]
    public void A_version_nothing_fits_is_an_error_that_lists_the_versions()
    {
        Assert.Equal(-1, Versions("^3"));
        var d = Assert.Single(_last!.Diagnostics, d => d.Severity == Severity.Error);
        Assert.Contains("no version that fits ^3", d.Message);
        Assert.Contains("1.0, 1.2", d.Hint);
    }

    [Fact]
    public void A_range_that_isnt_one_is_an_error()
    {
        Assert.Equal(-1, Versions("^banana"));
        Assert.Contains(_last!.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains("isn't a version range"));
    }

    private void AddNewerRetina()
    {
        var features = Path.Combine(_root, "features");
        File.Copy(Path.Combine(features, "retina.yml"), Path.Combine(features, "retina@1.0.yml"));
        Edit("features/retina.yml", "version: 1", "version: 1.2");
    }

    private ResolveResult ResolveBattlenet(string range = "")
    {
        var file = Path.Combine(_root, "overwatch-battlenet.yml");
        var text = File.ReadAllText(file);
        if (range.Length > 0) text = text.Replace("  - feature: retina\n", $"  - feature: retina\n    version: {range}\n");
        return new RecipeResolver(_root).Resolve(text, file);
    }

    [Fact]
    public void The_lock_decides_the_version_even_when_a_newer_one_exists()
    {
        AddNewerRetina();
        var r = ResolveBattlenet();
        Assert.DoesNotContain(r.Diagnostics, d => d.Severity == Severity.Error);
        Assert.Equal(new FixVersion(1, 0), RecipeLock.Take(r).Features["retina"].Version);
        Assert.Equal(new FixVersion(1, 2), RecipeLock.Take(new RecipeResolver(_root) { IgnoreLock = true }.Resolve(File.ReadAllText(Path.Combine(_root, "overwatch-battlenet.yml")), Path.Combine(_root, "overwatch-battlenet.yml"))).Features["retina"].Version);
    }

    [Fact]
    public void A_locked_version_whose_file_is_gone_is_an_error()
    {
        Edit("features/retina.yml", "version: 1", "version: 1.2");   // the 1.0 file was not kept
        var r = ResolveBattlenet();
        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains("locked at 1.0") && d.Message.Contains("no file"));
    }

    [Fact]
    public void A_locked_version_outside_the_recipes_range_is_an_error()
    {
        AddNewerRetina();
        var r = ResolveBattlenet("^2");
        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains("no version that fits ^2"));
        var r2 = ResolveBattlenet("1.2");
        Assert.Contains(r2.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains("outside the recipe's 1.2"));
    }

    [Fact]
    public void A_feature_can_extend_a_base_feature_and_both_are_locked()
    {
        File.WriteAllText(Path.Combine(_root, "features", "retina-plus.yml"), """
            name: Retina plus
            description: Retina and one more setting.
            author: Gamey
            kind: feature
            protocol: 1
            version: 1
            scope: generic
            extends: retina ^1
            environment:
              GAMEY_TEST_EXTRA: "1"
            """);
        var file = Path.Combine(_root, "overwatch-battlenet.yml");
        var r = new RecipeResolver(_root).Resolve(File.ReadAllText(file).Replace("  - feature: retina\n", "  - feature: retina-plus\n"), file);
        Assert.DoesNotContain(r.Diagnostics, d => d.Severity == Severity.Error);
        var snapshot = RecipeLock.Take(r);
        Assert.Contains("retina", snapshot.Features.Keys);
        Assert.Contains("retina-plus", snapshot.Features.Keys);
        Assert.Contains(r.Effective, e => e.Path == "environment.GAMEY_TEST_EXTRA");
    }

    [Fact]
    public void A_lock_opened_on_its_own_points_at_the_line_that_changed()
    {
        Edit("features/retina.yml", "    RetinaMode: \"Y\"", "    RetinaMode: \"N\"");
        var lockFile = RecipeLock.PathFor(_root, "overwatch-battlenet");
        var r = new RecipeResolver(_root).Resolve(File.ReadAllText(lockFile), lockFile);
        var d = Assert.Single(r.Diagnostics);
        Assert.Contains("feature retina: changed without a new version (still 1.0)", d.Message);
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
