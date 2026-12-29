using System.Security.Cryptography;
using Gamey.Core.Bottles;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

/// <summary>Features switched on for one bottle, `gamey bottle refresh`, and libraries features build from source.</summary>
public class BottleFeatureTests : BottleTestBase
{
    private const string TestShim = """
        name: Test shim
        kind: feature
        native:
          - name: test-shim
            arch: x86_64
            source: |
              int gamey_test_shim(void) { return 42; }
        environment:
          DYLD_INSERT_LIBRARIES: "{native:test-shim}"
          TEST_SHIM_LOG: "{bottle}/logs/test-shim"
        """;

    public BottleFeatureTests() => File.WriteAllText(Path.Combine(Recipes, "features", "test-shim.yml"), TestShim);

    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    [Fact]
    public async Task A_feature_added_to_one_bottle_reaches_only_that_bottle_and_keeps_its_programs()
    {
        var svc = Service();
        var mine = await svc.CreateAsync("mine", "overwatch-steam");
        var other = await svc.CreateAsync("other", "overwatch-steam");
        File.WriteAllText(Path.Combine(mine.Layout.Prefix, "installed-game.txt"), "big");
        svc.Pin("mine", "Game", @"C:\Games\Game.exe");
        var otherBefore = (Hash(other.Layout.ConfigFile), Hash(other.Layout.LockFile));
        Wine.Commands.Clear();

        var r = await svc.AddFeatureAsync("mine", "test-shim", []);

        var settings = r.Bottle.Config.Settings;
        Assert.Equal("{native:test-shim}", settings.Environment["DYLD_INSERT_LIBRARIES"]);
        Assert.Equal("test-shim", Assert.Single(r.Bottle.Config.ExtraFeatures).Name);
        Assert.Contains("feature on: test-shim", r.Changes);
        Assert.False(r.NeedsInit);
        Assert.True(File.Exists(Path.Combine(mine.Layout.Prefix, "installed-game.txt")));   // the game is still installed
        Assert.Single(svc.Get("mine").Config.Programs);
        Assert.Empty(Wine.Commands);                                                         // Wine was not set up again
        Assert.Equal(otherBefore, (Hash(other.Layout.ConfigFile), Hash(other.Layout.LockFile)));   // the other bottle wasn't touched
        Assert.Contains(svc.Get("mine").Lock!.ExtraFeatures, f => f.Name == "test-shim");
    }

    [Fact]
    public async Task The_native_library_is_built_and_filled_in_when_the_bottle_starts()
    {
        var svc = Service();
        await svc.CreateAsync("mine", "overwatch-steam");
        var r = await svc.AddFeatureAsync("mine", "test-shim", []);
        var native = Assert.Single(r.Bottle.Config.Settings.Native);

        var path = new NativeBuilder(Home).PathFor(native);
        Assert.True(File.Exists(path));
        var plan = await svc.PlanAsync("mine");
        Assert.Equal(path, plan.Env["DYLD_INSERT_LIBRARIES"]);
        Assert.Equal(Path.Combine(r.Bottle.Layout.Root, "logs", "test-shim"), plan.Env["TEST_SHIM_LOG"]);

        File.Delete(path);                                                                   // e.g. the tools folder was cleaned
        var ex = await Assert.ThrowsAsync<BottleException>(() => svc.PlanAsync("mine"));
        Assert.Contains("gamey bottle refresh mine", ex.Message);
        await svc.RefreshAsync("mine");
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task A_registry_copy_of_the_inserted_libraries_names_all_of_them_by_their_real_path()
    {
        File.WriteAllText(Path.Combine(Recipes, "features", "pad.yml"),
            "name: Pad\nkind: feature\nenvironment:\n  DYLD_INSERT_LIBRARIES: \"{bottle}/pad.dylib\"\nregistry:\n  HKCU\\Environment:\n    DYLD_INSERT_LIBRARIES: \"{bottle}/pad.dylib\"\n");
        WriteRecipe("two", "name: Two\nuses:\n  - feature: test-shim\n  - feature: pad\n");
        var svc = Service();
        var b = await svc.CreateAsync("two", "two");

        var reg = Assert.Single(Wine.Commands, c => c.Args[0] == "reg" && c.Args.Contains("DYLD_INSERT_LIBRARIES"));
        var shim = new NativeBuilder(Home).PathFor(Assert.Single(b.Config.Settings.Native));
        Assert.Equal($"{shim}:{b.Layout.Root}/pad.dylib", reg.Args[reg.Args.ToList().IndexOf("/d") + 1]);   // no {words} left, the shim not lost

        File.WriteAllText(Path.Combine(Recipes, "features", "test-shim.yml"), TestShim.Replace("42", "43"));   // builds to another file
        Assert.True((await svc.RefreshAsync("two")).NeedsInit);
    }

    [Fact]
    public async Task The_bottles_own_feature_survives_a_recreate_and_can_be_removed()
    {
        var svc = Service();
        await svc.CreateAsync("mine", "overwatch-steam");
        await svc.AddFeatureAsync("mine", "test-shim", []);

        var again = await svc.RecreateAsync("mine");
        Assert.True(again.Config.Settings.Environment.ContainsKey("DYLD_INSERT_LIBRARIES"));

        var off = await svc.RemoveFeatureAsync("mine", "test-shim");
        Assert.False(off.Bottle.Config.Settings.Environment.ContainsKey("DYLD_INSERT_LIBRARIES"));
        Assert.Empty(off.Bottle.Config.ExtraFeatures);
        Assert.Empty(off.Bottle.Config.Settings.Native);
        Assert.Contains("feature off: test-shim", off.Changes);
    }

    [Fact]
    public async Task Command_q_is_switched_per_bottle_without_a_new_engine()
    {
        // The recipe carries command-q switched off (its patch is in the engine); a bottle only adds options.
        var svc = Service();
        var b = await svc.CreateAsync("mine", "overwatch-steam");
        var engine = b.Config.Settings.EngineFingerprint;
        Assert.False(b.Config.Settings.Environment.ContainsKey("WINEMAC_COMMAND_Q"));

        var on = await svc.AddFeatureAsync("mine", "command-q", ["on", "not-in-game"]);
        Assert.Equal(engine, on.Bottle.Config.Settings.EngineFingerprint);
        Assert.Equal("1", on.Bottle.Config.Settings.Environment["WINEMAC_COMMAND_Q"]);
        Assert.Equal("Overwatch.exe", on.Bottle.Config.Settings.Environment["WINEMAC_COMMAND_Q_EXCEPT"]);   // {game_program}, filled in
        Assert.False(on.NeedsInit);

        var off = await svc.RemoveFeatureAsync("mine", "command-q");
        Assert.Equal(engine, off.Bottle.Config.Settings.EngineFingerprint);
        Assert.False(off.Bottle.Config.Settings.Environment.ContainsKey("WINEMAC_COMMAND_Q"));
        Assert.Contains(off.Bottle.Config.Settings.Features, f => f.Name == "command-q" && f.Options.Count == 0);
    }

    [Fact]
    public async Task Unknown_features_and_recipe_features_are_refused_without_saving_anything()
    {
        var svc = Service();
        var b = await svc.CreateAsync("mine", "overwatch-steam");
        var before = Hash(b.Layout.ConfigFile);

        await Assert.ThrowsAsync<BottleException>(() => svc.AddFeatureAsync("mine", "no-such-feature", []));
        Assert.Equal(before, Hash(b.Layout.ConfigFile));

        var ex = await Assert.ThrowsAsync<BottleException>(() => svc.RemoveFeatureAsync("mine", "metal"));
        Assert.Contains("comes from the recipe", ex.Message);
    }

    private const string TaggedShim = """
        name: Tagged shim
        kind: feature
        environment:
          TAGGED_MODE: log
        debug:
          verbose:
            description: More logging.
            kind: log
            environment:
              TAGGED_VERBOSE: "1"
        """;

    [Fact]
    public async Task Debug_tags_for_a_bottle_reach_only_that_bottle_and_survive_a_refresh()
    {
        File.WriteAllText(Path.Combine(Recipes, "features", "tagged.yml"), TaggedShim);
        var svc = Service();
        var mine = await svc.CreateAsync("mine", "overwatch-steam");
        var other = await svc.CreateAsync("other", "overwatch-steam");
        File.WriteAllText(Path.Combine(mine.Layout.Prefix, "installed-game.txt"), "big");
        var otherBefore = Hash(other.Layout.ConfigFile);

        var on = await svc.SetDebugTagsAsync("mine", ["verbose"], []);

        Assert.Equal(["tagged:verbose"], on.Bottle.Config.DebugTags);                   // stored with its full name
        Assert.Equal("1", on.Bottle.Config.Settings.Environment["TAGGED_VERBOSE"]);
        Assert.Equal("log", on.Bottle.Config.Settings.Environment["TAGGED_MODE"]);        // the feature was brought in
        Assert.Contains("debug tag on: tagged:verbose", on.Changes);
        Assert.True(File.Exists(Path.Combine(mine.Layout.Prefix, "installed-game.txt")));
        Assert.Equal(otherBefore, Hash(other.Layout.ConfigFile));

        var again = await svc.RefreshAsync("mine");
        Assert.Equal("1", again.Bottle.Config.Settings.Environment["TAGGED_VERBOSE"]);

        var off = await svc.SetDebugTagsAsync("mine", [], ["tagged:verbose"]);
        Assert.Empty(off.Bottle.Config.DebugTags);
        Assert.False(off.Bottle.Config.Settings.Environment.ContainsKey("TAGGED_VERBOSE"));
        Assert.False(off.Bottle.Config.Settings.Environment.ContainsKey("TAGGED_MODE"));
    }

    [Fact]
    public async Task Debug_tags_for_one_run_change_nothing_in_the_bottle()
    {
        File.WriteAllText(Path.Combine(Recipes, "features", "tagged.yml"), TaggedShim);
        var svc = Service();
        var b = await svc.CreateAsync("mine", "overwatch-steam");
        var before = (Hash(b.Layout.ConfigFile), Hash(b.Layout.LockFile));

        var plan = await svc.PlanAsync("mine", new RunOptions { DebugTags = ["verbose"] });

        Assert.Equal("1", plan.Env["TAGGED_VERBOSE"]);
        Assert.Contains("tagged:verbose", plan.Settings.DebugTags);
        Assert.Equal(before, (Hash(b.Layout.ConfigFile), Hash(b.Layout.LockFile)));
        Assert.False((await svc.PlanAsync("mine")).Env.ContainsKey("TAGGED_VERBOSE"));    // the next normal run is clean
    }

    private const string Tryable = """
        name: Tryable
        kind: feature
        options:
          fast:
            description: Goes fast (TRY_FAST=1).
            environment:
              TRY_FAST: "1"
        """;

    [Fact]
    public async Task An_option_tried_for_one_run_changes_nothing_in_the_bottle()
    {
        File.WriteAllText(Path.Combine(Recipes, "features", "tryable.yml"), Tryable);
        var svc = Service();
        var b = await svc.CreateAsync("mine", "overwatch-steam");
        var before = (Hash(b.Layout.ConfigFile), Hash(b.Layout.LockFile));

        var on = await svc.PlanAsync("mine", new RunOptions { TryOptions = ["tryable:fast"] });
        var hud = await svc.PlanAsync("mine", new RunOptions { TryOptions = ["metal:hud"] });

        Assert.Equal("1", on.Env["TRY_FAST"]);
        Assert.False(on.Env.ContainsKey("MTL_HUD_ENABLED"));
        Assert.Equal("1", hud.Env["MTL_HUD_ENABLED"]);
        Assert.Equal(before, (Hash(b.Layout.ConfigFile), Hash(b.Layout.LockFile)));
        var normal = await svc.PlanAsync("mine");
        Assert.False(normal.Env.ContainsKey("TRY_FAST"));
        Assert.False(normal.Env.ContainsKey("MTL_HUD_ENABLED"));
    }

    [Fact]
    public async Task The_performance_display_is_a_choice_that_stays_with_the_bottle()
    {
        var svc = Service();
        await svc.CreateAsync("mine", "overwatch-steam");
        Assert.False(BottleService.ShowsPerformance(svc.Get("mine").Config));   // the recipe leaves it off

        svc.SetPerformanceDisplay("mine", true);
        await svc.RefreshAsync("mine");
        Assert.True(BottleService.ShowsPerformance(svc.Get("mine").Config));
        Assert.Equal("1", (await svc.PlanAsync("mine")).Env["MTL_HUD_ENABLED"]);
        Assert.Empty(svc.PendingChanges("mine"));   // a choice, not something an update takes back
    }

    [Fact]
    public async Task The_performance_display_can_be_off_where_the_recipe_has_it_on()
    {
        var svc = Service();
        await svc.CreateAsync("mine", "debug-metal");
        Assert.True(BottleService.ShowsPerformance(svc.Get("mine").Config));
        svc.SetPerformanceDisplay("mine", false);
        var env = (await svc.PlanAsync("mine")).Env;
        Assert.False(env.ContainsKey("MTL_HUD_ENABLED") || env.ContainsKey("MTL_HUD_DISABLE_MENU_BAR"));
    }

    [Theory]
    [InlineData("-metal:no-such-option", "isn't switched on")]
    [InlineData("metal:no-such-option", "not an option")]
    [InlineData("metal", "feature:option")]
    public async Task Options_that_cant_be_tried_are_refused(string tryOption, string message)
    {
        var svc = Service();
        await svc.CreateAsync("mine", "overwatch-steam");
        var ex = await Assert.ThrowsAsync<BottleException>(() => svc.PlanAsync("mine", new RunOptions { TryOptions = [tryOption] }));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public async Task Unknown_debug_tags_are_refused_without_saving()
    {
        var svc = Service();
        var b = await svc.CreateAsync("mine", "overwatch-steam");
        var before = Hash(b.Layout.ConfigFile);
        var ex = await Assert.ThrowsAsync<BottleException>(() => svc.SetDebugTagsAsync("mine", ["no-such-tag"], []));
        Assert.Contains("no debug tag", ex.Message);
        Assert.Equal(before, Hash(b.Layout.ConfigFile));
    }

    [Fact]
    public async Task Refresh_to_an_engine_that_isnt_built_waits_for_it_instead_of_staying_ready()
    {
        var svc = Service(wineAvailable: false);
        var b = await svc.CreateAsync("mine", "overwatch-steam");
        Assert.Equal(BottleStatus.NeedsEngine, b.Status);

        b.Config.Status = BottleStatus.Ready;   // as if it was ready on an older engine
        BottleYaml.Write(b.Layout.ConfigFile, b.Config, "");
        var r = await svc.RefreshAsync("mine");

        Assert.Equal(BottleStatus.NeedsEngine, r.Bottle.Status);
    }

    [Fact]
    public async Task Refresh_takes_recipe_changes_in_and_keeps_the_prefix()
    {
        var svc = Service();
        var b = await svc.CreateAsync("mine", "overwatch-steam");
        File.WriteAllText(Path.Combine(b.Layout.Prefix, "installed-game.txt"), "big");
        File.AppendAllText(Path.Combine(Recipes, "overwatch-steam.yml"), "\nenvironment:\n  NEW_SETTING: \"yes\"\n");

        var r = await svc.RefreshAsync("mine");

        Assert.Equal("yes", r.Bottle.Config.Settings.Environment["NEW_SETTING"]);
        Assert.Contains("environment added: NEW_SETTING=yes", r.Changes);
        Assert.True(File.Exists(Path.Combine(b.Layout.Prefix, "installed-game.txt")));
        Assert.Equal(BottleStatus.Ready, r.Bottle.Status);
    }
}
