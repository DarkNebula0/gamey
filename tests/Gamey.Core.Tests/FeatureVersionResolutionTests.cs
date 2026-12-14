using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>
/// Feature versions in a throwaway recipes folder: which file a range picks, several requests for one feature, extends,
/// the setup's lock, and `recipe bump / outdated / impact`. Each feature file sets WHICH to its own version, so the
/// effective environment shows which file was used.
/// </summary>
public class FeatureVersionResolutionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gamey-fver").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private void Write(string rel, string text)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    /// <summary>features/name.yml (current) or features/name@file.yml (an older or other variant).</summary>
    private void Feature(string name, string? version, string? file = null, string extra = "")
    {
        var v = version is null ? "" : $"version: {version}\n";
        Write($"features/{name}{(file is null ? "" : "@" + file)}.yml",
            $"name: {name}\nkind: feature\n{v}{extra}environment:\n  WHICH_{name.ToUpperInvariant().Replace('-', '_')}: \"{version ?? "none"}\"\n");
    }

    /// <summary>A setup using each (feature, range) in order; range "" leaves the version line out.</summary>
    private void Setup(string name, params (string Feature, string Range)[] uses)
    {
        var lines = string.Concat(uses.Select(u => $"  - feature: {u.Feature}\n" + (u.Range.Length > 0 ? $"    version: \"{u.Range}\"\n" : "")));
        Write(name + ".yml", $"name: {name}\nkind: recipe\nuses:\n{lines}");
    }

    private ResolveResult Resolve(string setup, RecipeResolver? resolver = null)
    {
        var file = Path.Combine(_root, setup + ".yml");
        return (resolver ?? new RecipeResolver(_root)).Resolve(File.ReadAllText(file), file);
    }

    private static string? Which(ResolveResult r, string feature) => r.Get("environment.WHICH_" + feature.ToUpperInvariant().Replace('-', '_'));

    private static void NoErrors(ResolveResult r) =>
        Assert.True(!r.HasErrors, string.Join("\n", r.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Message)));

    private static Diagnostic Error(ResolveResult r) => Assert.Single(r.Diagnostics, d => d.Severity == Severity.Error);

    /// <summary>Locks the setup at what it resolves to now (what `gamey recipe lock` writes).</summary>
    private void Lock(string setup)
    {
        var r = Resolve(setup);
        NoErrors(r);
        Write($"locks/{setup}.yml", RecipeLock.Write(setup, RecipeLock.Take(r), "2026-12-12", null));
    }

    private FixVersion LockedVersion(string setup, string feature) => RecipeVersions.ReadLock(_root, setup).Snapshot.Features[feature].Version;

    /// <summary>fx 1.0 (kept as fx@1.0), 1.1 (fx@1.1), 1.2 (the current file) and 2.0 (fx@2.0).</summary>
    private void FourVersions()
    {
        Feature("fx", "1.0", "1.0");
        Feature("fx", "1.1", "1.1");
        Feature("fx", "1.2");
        Feature("fx", "2.0", "2.0");
    }

    // ---------------------------------------------------------------- which file a range picks

    [Theory]
    [InlineData("", "2.0")]
    [InlineData("*", "2.0")]
    [InlineData("^1", "1.2")]
    [InlineData("^1.1", "1.2")]
    [InlineData("^2", "2.0")]
    [InlineData("1", "1.0")]
    [InlineData("1.0", "1.0")]
    [InlineData("1.1", "1.1")]
    [InlineData("2", "2.0")]
    public void A_range_picks_the_newest_file_it_allows(string range, string expected)
    {
        FourVersions();
        Setup("game", ("fx", range));
        var r = Resolve("game");
        NoErrors(r);
        Assert.Equal(expected, Which(r, "fx"));
        Assert.Equal(expected, RecipeLock.Take(r).Features["fx"].Version.ToString());
    }

    [Theory]
    [InlineData("^3")]
    [InlineData("^1.3")]
    [InlineData("1.5")]
    [InlineData("3")]
    public void A_range_no_file_fits_is_an_error_listing_the_versions_in_order(string range)
    {
        FourVersions();
        Setup("game", ("fx", range));
        var d = Error(Resolve("game"));
        Assert.Contains("no version that fits", d.Message);
        Assert.Contains("1.0, 1.1, 1.2, 2.0", d.Hint);
    }

    [Theory]
    [InlineData("^")]
    [InlineData("~1")]
    [InlineData(">=1")]
    [InlineData("1.x")]
    [InlineData("latest")]
    public void A_range_written_another_way_is_an_error_that_says_how_to_write_it(string range)
    {
        FourVersions();
        Setup("game", ("fx", range));
        var d = Error(Resolve("game"));
        Assert.Contains($"'{range}' isn't a version range for feature fx", d.Message);
        Assert.Contains("^1", d.Hint);
    }

    [Fact]
    public void Minor_versions_compare_as_numbers_not_text()
    {
        Feature("fx", "1.9", "1.9");
        Feature("fx", "1.10");
        Setup("game", ("fx", "^1"));
        Assert.Equal("1.10", Which(Resolve("game"), "fx"));
    }

    [Fact]
    public void A_current_file_without_a_version_counts_as_1_0()
    {
        Feature("fx", null);
        Setup("game", ("fx", "1.0"));
        var r = Resolve("game");
        NoErrors(r);
        Assert.Equal(new FixVersion(1, 0), RecipeLock.Take(r).Features["fx"].Version);
    }

    [Fact]
    public void A_feature_that_only_exists_as_a_variant_file_resolves()
    {
        Feature("fx", "1.3", "1.3");
        Setup("game", ("fx", "^1"));
        var r = Resolve("game");
        NoErrors(r);
        Assert.Equal("1.3", Which(r, "fx"));
    }

    [Fact]
    public void Variant_files_whose_name_is_not_a_version_are_ignored()
    {
        Feature("fx", "1.0");
        Feature("fx", "9.0", "banana");
        Feature("fx", "9.0", "0");
        Feature("fx", "9.0", "1.2.3");
        Assert.Equal([new FixVersion(1, 0)], new RecipeResolver(_root).AvailableVersions("fx").Select(a => a.Version));
    }

    [Fact]
    public void A_feature_whose_name_starts_like_another_does_not_count_as_its_version()
    {
        Feature("fx", "1.0");
        Feature("fx-extra", "5.0");
        Feature("fx-extra", "4.0", "4.0");
        Assert.Equal([new FixVersion(1, 0)], new RecipeResolver(_root).AvailableVersions("fx").Select(a => a.Version));
    }

    [Fact]
    public void An_unknown_feature_with_a_range_says_there_is_no_such_feature()
    {
        FourVersions();
        Setup("game", ("fz", "^1"));
        var d = Error(Resolve("game"));
        Assert.Contains("no feature called 'fz'", d.Message);
        Assert.Contains("fx", d.Hint);
    }

    // ---------------------------------------------------------------- one feature asked for more than once

    [Fact]
    public void Two_ranges_that_share_a_version_use_it_once()
    {
        FourVersions();
        Write("features/needs-old.yml", "name: needs-old\nkind: feature\nversion: 1\nuses:\n  - feature: fx\n    version: \"1.1\"\n");
        Setup("game", ("needs-old", ""), ("fx", "^1"));
        var r = Resolve("game");
        NoErrors(r);
        Assert.Equal("1.1", Which(r, "fx"));
        Assert.Single(r.Features, f => f.Name == "fx");
    }

    [Fact]
    public void The_order_of_two_ranges_that_share_a_version_does_not_matter()
    {
        FourVersions();
        Write("features/needs-old.yml", "name: needs-old\nkind: feature\nversion: 1\nuses:\n  - feature: fx\n    version: \"1.1\"\n");
        Setup("game", ("fx", "^1"), ("needs-old", ""));
        var r = Resolve("game");
        NoErrors(r);
        Assert.Equal("1.1", Which(r, "fx"));
        Assert.Single(r.Features, f => f.Name == "fx");
        Assert.Equal(new FixVersion(1, 1), RecipeLock.Take(r).Features["fx"].Version);
    }

    [Fact]
    public void Three_ranges_get_the_newest_version_all_of_them_allow()
    {
        Feature("fx", "1.0", "1.0");
        Feature("fx", "1.1", "1.1");
        Feature("fx", "1.2", "1.2");
        Feature("fx", "1.3");
        Write("features/a.yml", "name: a\nkind: feature\nversion: 1\nuses:\n  - feature: fx\n    version: \"^1.1\"\n");
        Write("features/b.yml", "name: b\nkind: feature\nversion: 1\nuses:\n  - feature: fx\n    version: \"1.2\"\n");
        Setup("game", ("fx", ""), ("a", ""), ("b", ""));
        var r = Resolve("game");
        NoErrors(r);
        Assert.Equal("1.2", Which(r, "fx"));
    }

    [Fact]
    public void A_shared_version_found_late_also_reaches_a_feature_the_bottle_adds()
    {
        FourVersions();
        Write("features/needs-old.yml", "name: needs-old\nkind: feature\nversion: 1\nuses:\n  - feature: fx\n    version: \"1.0\"\n");
        Setup("game", ("fx", ""));
        var file = Path.Combine(_root, "game.yml");
        var r = new RecipeResolver(_root).Resolve(File.ReadAllText(file), file, [new FeatureUse { Name = "needs-old" }]);
        NoErrors(r);
        Assert.Equal("1.0", Which(r, "fx"));
    }

    [Fact]
    public void With_a_lock_a_range_that_rules_out_the_locked_version_is_still_an_error()
    {
        FourVersions();
        Setup("game", ("fx", "^1"));
        Lock("game");   // 1.2
        Write("features/needs-old.yml", "name: needs-old\nkind: feature\nversion: 1\nuses:\n  - feature: fx\n    version: \"1.1\"\n");
        Setup("game", ("fx", "^1"), ("needs-old", ""));
        Assert.Contains("outside the recipe's 1.1", Error(Resolve("game")).Message);
    }

    [Fact]
    public void Two_ranges_no_single_version_fits_are_an_error_naming_both()
    {
        FourVersions();
        Write("features/needs-two.yml", "name: needs-two\nkind: feature\nversion: 1\nuses:\n  - feature: fx\n    version: \"^2\"\n");
        Setup("game", ("fx", "^1"), ("needs-two", ""));
        var d = Error(Resolve("game"));
        Assert.Contains("^1.0", d.Message);
        Assert.Contains("^2.0", d.Message);
        Assert.Contains("no single version fits", d.Message);
    }

    [Fact]
    public void A_bottles_own_feature_follows_the_version_the_recipe_chose()
    {
        FourVersions();
        Setup("game", ("fx", "1.1"));
        var file = Path.Combine(_root, "game.yml");
        var r = new RecipeResolver(_root).Resolve(File.ReadAllText(file), file, [new FeatureUse { Name = "fx" }]);
        NoErrors(r);
        Assert.Equal("1.1", Which(r, "fx"));
    }

    // ---------------------------------------------------------------- extends

    [Theory]
    [InlineData("fx", "2.0")]
    [InlineData("fx ^1", "1.2")]
    [InlineData("fx 1.0", "1.0")]
    public void Extends_takes_a_range_like_uses(string extends, string expected)
    {
        FourVersions();
        Write("features/fx-plus.yml", $"name: fx-plus\nkind: feature\nversion: 1\nextends: {extends}\nenvironment:\n  PLUS: \"1\"\n");
        Setup("game", ("fx-plus", ""));
        var r = Resolve("game");
        NoErrors(r);
        Assert.Equal(expected, Which(r, "fx"));
        Assert.Equal("1", r.Get("environment.PLUS"));
    }

    [Fact]
    public void Extends_with_a_range_nothing_fits_is_an_error_in_the_extending_feature()
    {
        FourVersions();
        Write("features/fx-plus.yml", "name: fx-plus\nkind: feature\nversion: 1\nextends: fx ^7\n");
        Setup("game", ("fx-plus", ""));
        var d = Error(Resolve("game"));
        Assert.Contains("no version that fits ^7", d.Message);
        Assert.EndsWith("fx-plus.yml", d.File);
    }

    [Fact]
    public void Extends_and_uses_asking_for_versions_no_single_one_fits_is_an_error()
    {
        FourVersions();
        Write("features/fx-plus.yml", "name: fx-plus\nkind: feature\nversion: 1\nextends: fx 1.0\n");
        Setup("game", ("fx-plus", ""), ("fx", "^2"));
        Assert.Contains("no single version fits", Error(Resolve("game")).Message);
    }

    // ---------------------------------------------------------------- the setup's lock

    [Fact]
    public void A_lock_written_with_a_minor_version_reads_back_the_same()
    {
        FourVersions();
        Setup("game", ("fx", "^1"));
        Lock("game");
        Assert.Contains("version: 1.2\n", File.ReadAllText(RecipeLock.PathFor(_root, "game")));
        Assert.Equal(new FixVersion(1, 2), LockedVersion("game", "fx"));
    }

    [Fact]
    public void A_lock_written_by_hand_with_a_whole_number_reads_as_major_dot_zero()
    {
        var text = "recipe: game\ntested: \"2026-12-12\"\nfeatures:\n  - feature: fx\n    version: 2\n    hash: abc\n";
        Assert.Equal(new FixVersion(2, 0), RecipeLock.Read(text, out _)!.Snapshot.Features["fx"].Version);
    }

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("^1")]
    [InlineData("0")]
    public void A_lock_with_a_version_that_isnt_one_cannot_be_read(string version)
    {
        var text = $"recipe: game\nfeatures:\n  - feature: fx\n    version: \"{version}\"\n    hash: abc\n";
        Assert.Null(RecipeLock.Read(text, out var problem));
        Assert.Contains("'version'", problem);
    }

    [Fact]
    public void The_lock_keeps_the_version_after_newer_files_arrive_and_IgnoreLock_shows_the_update()
    {
        Feature("fx", "1.0");
        Setup("game", ("fx", "^1"));
        Lock("game");
        Feature("fx", "1.0", "1.0");
        Feature("fx", "1.5");

        var locked = Resolve("game");
        NoErrors(locked);
        Assert.Equal("1.0", Which(locked, "fx"));
        Assert.Empty(locked.UntestedChanges);
        Assert.Equal("1.5", Which(Resolve("game", new RecipeResolver(_root) { IgnoreLock = true }), "fx"));
    }

    [Fact]
    public void Locked_versions_given_to_the_resolver_win_over_the_lock_file()
    {
        FourVersions();
        Setup("game", ("fx", "^1"));
        Lock("game");   // 1.2
        var r = Resolve("game", new RecipeResolver(_root) { Locked = new Dictionary<string, FixVersion> { ["fx"] = new FixVersion(1, 1) } });
        NoErrors(r);
        Assert.Equal("1.1", Which(r, "fx"));
        Assert.Contains("feature fx: 1.2 → 1.1", r.UntestedChanges);
    }

    [Fact]
    public void A_feature_the_lock_does_not_name_yet_takes_the_newest_its_range_allows()
    {
        FourVersions();
        Feature("other", "1.0");
        Setup("game", ("other", ""));
        Lock("game");
        Setup("game", ("other", ""), ("fx", "^1"));
        var r = Resolve("game");
        NoErrors(r);
        Assert.Equal("1.2", Which(r, "fx"));
        Assert.Contains(r.UntestedChanges, c => c.Contains("fx"));
    }

    [Fact]
    public void A_lock_in_another_folder_than_the_setup_is_not_followed()
    {
        FourVersions();
        Setup("game", ("fx", "^1"));
        Write("locks/game.yml", RecipeLock.Write("game", new LockSnapshot { Features = { ["fx"] = new LockedFix(new FixVersion(1, 0), "x", []) } }, "2026-12-12", null));
        Directory.CreateDirectory(Path.Combine(_root, "elsewhere"));
        var copy = Path.Combine(_root, "elsewhere", "game.yml");
        File.Copy(Path.Combine(_root, "game.yml"), copy);
        var r = new RecipeResolver(_root).Resolve(File.ReadAllText(copy), copy);
        NoErrors(r);
        Assert.Equal("1.2", Which(r, "fx"));
    }

    // ---------------------------------------------------------------- recipe outdated / bump / impact

    [Fact]
    public void Outdated_lists_a_feature_new_to_the_recipe_without_a_locked_version()
    {
        FourVersions();
        Feature("other", "1.0");
        Setup("game", ("other", ""));
        Lock("game");
        Setup("game", ("other", ""), ("fx", "^1"));
        var row = RecipeVersions.Outdated(_root, "game").Single(r => r.Name == "fx");
        Assert.Null(row.Locked);
        Assert.Equal(new FixVersion(1, 2), row.Wanted);
        Assert.Equal(new FixVersion(2, 0), row.Latest);
        Assert.False(row.Behind);
        Assert.True(row.BlockedByRange);
    }

    [Fact]
    public void Outdated_marks_a_feature_changed_without_a_new_version()
    {
        Feature("fx", "1.0");
        Setup("game", ("fx", ""));
        Lock("game");
        var file = Path.Combine(_root, "features", "fx.yml");
        File.WriteAllText(file, File.ReadAllText(file) + "  CHANGED: \"1\"\n");   // same version, does something new
        var row = Assert.Single(RecipeVersions.Outdated(_root, "game"));
        Assert.True(row.ContentChanged);
        Assert.False(row.Behind);
    }

    [Fact]
    public void Outdated_and_bump_need_a_lock()
    {
        Feature("fx", "1.0");
        Setup("game", ("fx", ""));
        Assert.Contains("no lock", Assert.Throws<InvalidOperationException>(() => RecipeVersions.Outdated(_root, "game")).Message);
        Assert.Contains("no lock", Assert.Throws<InvalidOperationException>(() => RecipeVersions.Bump(_root, "game", null, null, latest: false)).Message);
        Assert.Contains("no setup", Assert.Throws<InvalidOperationException>(() => { Write("locks/gone.yml", "recipe: gone\n"); RecipeVersions.Outdated(_root, "gone"); }).Message);
    }

    [Fact]
    public void Bump_without_a_feature_moves_every_feature_that_is_behind()
    {
        Feature("fx", "1.0");
        Feature("fy", "1.0");
        Feature("fz", "1.0");
        Setup("game", ("fx", "^1"), ("fy", "^1"), ("fz", "^1"));
        Lock("game");
        Feature("fx", "1.0", "1.0"); Feature("fx", "1.3");
        Feature("fy", "1.0", "1.0"); Feature("fy", "1.1");

        Assert.Equal(["fx 1.0 → 1.3", "fy 1.0 → 1.1"], RecipeVersions.Bump(_root, "game", null, null, latest: false));
        Assert.Equal(new FixVersion(1, 3), LockedVersion("game", "fx"));
        Assert.Equal(new FixVersion(1, 1), LockedVersion("game", "fy"));
        Assert.Equal(new FixVersion(1, 0), LockedVersion("game", "fz"));
        var r = Resolve("game");
        Assert.Equal("1.3", Which(r, "fx"));
        Assert.Equal("1.1", Which(r, "fy"));
    }

    [Fact]
    public void Bump_with_one_feature_leaves_the_others()
    {
        Feature("fx", "1.0");
        Feature("fy", "1.0");
        Setup("game", ("fx", ""), ("fy", ""));
        Lock("game");
        Feature("fx", "1.0", "1.0"); Feature("fx", "1.3");
        Feature("fy", "1.0", "1.0"); Feature("fy", "1.1");

        Assert.Equal(["fy 1.0 → 1.1"], RecipeVersions.Bump(_root, "game", "fy", null, latest: false));
        Assert.Equal(new FixVersion(1, 0), LockedVersion("game", "fx"));
    }

    [Fact]
    public void Bump_stays_within_the_range_and_latest_goes_past_it_only_when_the_range_allows()
    {
        FourVersions();
        Setup("game", ("fx", "1.0"));
        Lock("game");
        Assert.Empty(RecipeVersions.Bump(_root, "game", "fx", null, latest: false));   // 1.0 exactly: nothing newer within

        var before = File.ReadAllText(RecipeLock.PathFor(_root, "game"));
        var ex = Assert.Throws<InvalidOperationException>(() => RecipeVersions.Bump(_root, "game", "fx", null, latest: true));
        Assert.Contains("outside the recipe's 1.0", ex.Message);
        Assert.Equal(before, File.ReadAllText(RecipeLock.PathFor(_root, "game")));   // a bump that doesn't resolve writes nothing

        Setup("game", ("fx", ""));
        Assert.Equal(["fx 1.0 → 2.0"], RecipeVersions.Bump(_root, "game", "fx", null, latest: true));
    }

    [Fact]
    public void Bump_to_a_named_older_version_moves_the_lock_back()
    {
        FourVersions();
        Setup("game", ("fx", "^1"));
        Lock("game");   // 1.2
        Assert.Equal(["fx 1.2 → 1.1"], RecipeVersions.Bump(_root, "game", "fx", new FixVersion(1, 1), latest: false));
        Assert.Equal("1.1", Which(Resolve("game"), "fx"));
    }

    [Fact]
    public void Bump_to_a_version_without_a_file_is_refused_and_writes_nothing()
    {
        FourVersions();
        Setup("game", ("fx", "^1"));
        Lock("game");
        var before = File.ReadAllText(RecipeLock.PathFor(_root, "game"));
        var ex = Assert.Throws<InvalidOperationException>(() => RecipeVersions.Bump(_root, "game", "fx", new FixVersion(1, 7), latest: false));
        Assert.Contains("no file for that version", ex.Message);
        Assert.Equal(before, File.ReadAllText(RecipeLock.PathFor(_root, "game")));
    }

    [Fact]
    public void Bump_to_the_version_already_locked_changes_nothing()
    {
        FourVersions();
        Setup("game", ("fx", "^1"));
        Lock("game");
        Assert.Empty(RecipeVersions.Bump(_root, "game", "fx", new FixVersion(1, 2), latest: false));
        Assert.Equal("2026-12-12", RecipeVersions.ReadLock(_root, "game").Tested);
    }

    [Fact]
    public void Bump_keeps_options_and_records_the_new_hash()
    {
        Feature("fx", "1.0", extra: "options:\n  slim:\n    environment:\n      SLIM: \"1\"\n");
        Write("game.yml", "name: game\nkind: recipe\nuses:\n  - feature: fx\n    options: [slim]\n");
        Lock("game");
        var oldHash = RecipeVersions.ReadLock(_root, "game").Snapshot.Features["fx"].Hash;
        Feature("fx", "1.0", "1.0", "options:\n  slim:\n    environment:\n      SLIM: \"1\"\n");
        Feature("fx", "1.1", extra: "options:\n  slim:\n    environment:\n      SLIM: \"2\"\n");

        RecipeVersions.Bump(_root, "game", "fx", null, latest: false);
        var now = RecipeVersions.ReadLock(_root, "game").Snapshot.Features["fx"];
        Assert.Equal(["slim"], now.Options);
        Assert.NotEqual(oldHash, now.Hash);
        Assert.Empty(Resolve("game").UntestedChanges);   // the bumped lock matches what the setup now resolves to
    }

    [Fact]
    public void Impact_groups_setups_that_would_take_the_same_step()
    {
        Feature("fx", "1.0");
        Setup("a", ("fx", "^1"));
        Setup("b", ("fx", ""));
        Setup("c", ("fx", "1.0"));
        Lock("a"); Lock("b"); Lock("c");
        Feature("fx", "1.0", "1.0");
        Feature("fx", "1.1", "1.1");
        Feature("fx", "2.0");

        var items = RecipeVersions.Impact(_root, "fx");
        Assert.Equal(2, items.Count);
        Assert.True(items[0].Major);   // major steps come first
        Assert.Equal(["b"], items[0].Setups);
        Assert.Equal(new FixVersion(2, 0), items[0].To);
        Assert.False(items[1].Major);
        Assert.Equal(["a"], items[1].Setups);
        Assert.Equal(new FixVersion(1, 1), items[1].To);
    }

    [Fact]
    public void Impact_without_locks_is_empty() => Assert.Empty(RecipeVersions.Impact(_root));

    // ---------------------------------------------------------------- recipe status

    private void Game(string id, params string[] setups) => Write($"games/{id}.yml",
        $"name: {id} game\nkind: game\ninstalls:\n" + string.Concat(setups.Select(s => $"  - name: {s}\n    recipe: {s}\n")));

    [Fact]
    public void Status_shows_each_setup_tested_changed_bumped_unlocked_wip_or_broken()
    {
        Feature("fx", "1.0");   // 'changed' uses it, and it changes below
        Feature("fy", "1.0");   // 'tested' uses it, and it stays
        Feature("fz", "1.0");   // 'bumped' uses it, and gets a 1.1 its lock is bumped to
        Setup("tested", ("fy", ""));
        Setup("changed", ("fx", ""));
        Setup("bumped", ("fz", "^1"));
        Setup("new", ("fy", ""));
        Setup("tuning", ("fy", ""));
        File.AppendAllText(Path.Combine(_root, "tuning.yml"), "wip: still tuning\n");
        Setup("broken", ("nope", ""));
        Game("one", "tested", "changed", "bumped");
        Game("two", "new", "tuning", "broken");
        Lock("tested"); Lock("changed"); Lock("bumped");

        File.AppendAllText(Path.Combine(_root, "features", "fx.yml"), "  CHANGED: \"1\"\n");
        Feature("fz", "1.0", "1.0");
        Feature("fz", "1.1");
        Assert.Equal(["fz 1.0 → 1.1"], RecipeVersions.Bump(_root, "bumped", "fz", null, latest: false));

        var all = RecipeVersions.Status(_root);
        SetupStatus Of(string s) => all.Single(x => x.Setup == s);
        Assert.Equal(PlaytestState.ChangedSinceTested, Of("changed").State);
        Assert.Equal(PlaytestState.Tested, Of("tested").State);
        Assert.Equal("2026-12-12", Of("tested").Tested);
        Assert.Empty(Of("tested").Changes);
        Assert.Equal("one game", Of("tested").Game);
        Assert.Equal(PlaytestState.BumpedUntested, Of("bumped").State);
        Assert.Equal(PlaytestState.NotLocked, Of("new").State);
        Assert.False(Of("new").IsWip);
        Assert.Equal(PlaytestState.NotLocked, Of("tuning").State);
        Assert.Equal("Work in progress: still tuning", Of("tuning").Wip);
        Assert.Equal(PlaytestState.Broken, Of("broken").State);
        Assert.Contains(Of("broken").Problems, p => p.Contains("no feature called 'nope'"));

        // most urgent first, work in progress last
        Assert.Equal(["broken", "changed", "bumped", "new", "tested", "tuning"], all.Select(s => s.Setup));
    }

    [Fact]
    public void Status_names_what_changed_since_a_setup_was_tested()
    {
        Feature("fx", "1.0");
        Setup("game", ("fx", ""));
        Game("g", "game");
        Lock("game");
        File.AppendAllText(Path.Combine(_root, "features", "fx.yml"), "  CHANGED: \"1\"\n");
        var s = Assert.Single(RecipeVersions.Status(_root));
        Assert.Equal(PlaytestState.ChangedSinceTested, s.State);
        Assert.Equal(["feature fx: changed without a new version (still 1.0)"], s.Changes);

        Lock("game");   // play-tested again
        Assert.Equal(PlaytestState.Tested, Assert.Single(RecipeVersions.Status(_root)).State);
    }

    [Fact]
    public void Status_lists_a_locked_setup_no_game_names_and_a_lock_that_cannot_be_read()
    {
        Feature("fx", "1.0");
        Setup("loose", ("fx", ""));
        Lock("loose");
        Setup("garbled", ("fx", ""));
        Write("locks/garbled.yml", "recipe: garbled\nfeatures: nope\n");
        var all = RecipeVersions.Status(_root);
        Assert.Equal("-", all.Single(s => s.Setup == "loose").Game);
        Assert.Equal(PlaytestState.Tested, all.Single(s => s.Setup == "loose").State);
        var garbled = all.Single(s => s.Setup == "garbled");
        Assert.Equal(PlaytestState.Broken, garbled.State);
        Assert.Contains(garbled.Problems, p => p.Contains("lock can't be read"));
    }
}
