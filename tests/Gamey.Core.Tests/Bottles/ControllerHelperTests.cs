using Gamey.Core.Bottles;

namespace Gamey.Core.Tests.Bottles;

public sealed class ControllerHelperTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gamey-controller-" + Guid.NewGuid().ToString("N"));
    private string UserHome => Path.Combine(_root, "home");
    private string Apps => Path.Combine(_root, "apps");
    private BottleLayout Layout => new(Path.Combine(_root, "bottle"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string FakeApp(string parent, string helper = "helper-v1")
    {
        var app = Path.Combine(parent, "Nokcandu.app");
        Directory.CreateDirectory(Path.Combine(app, "Contents", "Resources"));
        File.WriteAllText(ControllerHelper.HelperIn(app), helper);
        return app;
    }

    private static BottleSettings Settings(string? present = null)
    {
        var s = new BottleSettings();
        if (present is not null) s.Environment["GAMEY_CONTROLLER_PRESENT"] = present;
        return s;
    }

    [Fact]
    public void Missing_app_stops_the_start_with_install_instructions()
    {
        var ex = Assert.Throws<BottleException>(() => ControllerHelper.Prepare(Layout, Settings(), UserHome, Apps));
        Assert.Contains("Nokcanlaunch", ex.Message);
    }

    [Fact]
    public void Copies_the_helper_and_writes_a_minimal_profile()
    {
        FakeApp(Path.Combine(UserHome, "Applications"));
        Assert.Null(ControllerHelper.Prepare(Layout, Settings("ds4"), UserHome, Apps));
        var dir = ControllerHelper.StateDir(Layout);
        Assert.Equal("helper-v1", File.ReadAllText(Path.Combine(dir, ControllerHelper.HelperFile)));
        Assert.Equal("nokpad 1\npresent ds4\n", File.ReadAllText(Path.Combine(dir, "pad-map")));
    }

    [Fact]
    public void Defaults_to_xbox_and_prefers_the_users_applications_folder()
    {
        FakeApp(Apps, "system");
        FakeApp(Path.Combine(UserHome, "Applications"), "user");
        ControllerHelper.Prepare(Layout, Settings(), UserHome, Apps);
        var dir = ControllerHelper.StateDir(Layout);
        Assert.Equal("user", File.ReadAllText(Path.Combine(dir, ControllerHelper.HelperFile)));
        Assert.Contains("present xbox", File.ReadAllText(Path.Combine(dir, "pad-map")));
    }

    [Fact]
    public void A_profile_kept_as_pad_map_user_wins_and_a_new_helper_replaces_the_old()
    {
        var app = FakeApp(Apps);
        var dir = ControllerHelper.StateDir(Layout);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "pad-map.user"), "nokpad 1\npresent switchpro\nplayer 1 asis\n");
        ControllerHelper.Prepare(Layout, Settings("ds4"), UserHome, Apps);
        Assert.Contains("player 1 asis", File.ReadAllText(Path.Combine(dir, "pad-map")));
        File.WriteAllText(ControllerHelper.HelperIn(app), "helper-v2-longer");
        ControllerHelper.Prepare(Layout, Settings(), UserHome, Apps);
        Assert.Equal("helper-v2-longer", File.ReadAllText(Path.Combine(dir, ControllerHelper.HelperFile)));
    }

    [Fact]
    public void Clears_the_bottles_off_switch_and_warns_about_the_global_one()
    {
        FakeApp(Apps);
        var dir = ControllerHelper.StateDir(Layout);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "pad-driver-off"), "");
        var global = Path.Combine(UserHome, "Library", "Application Support", "Nokcandu");
        Directory.CreateDirectory(global);
        File.WriteAllText(Path.Combine(global, "controller-profiles-off"), "");
        var note = ControllerHelper.Prepare(Layout, Settings(), UserHome, Apps);
        Assert.False(File.Exists(Path.Combine(dir, "pad-driver-off")));
        Assert.Contains("switched off", note);
    }
}

/// <summary>The controller feature through a bottle's life: macOS ends any program whose inserted library is missing.</summary>
public class ControllerBottleTests : BottleTestBase
{
    private string Mac => Path.Combine(Home, "mac");

    private BottleService Pads(bool installed = true)
    {
        if (installed)
        {
            var helper = ControllerHelper.HelperIn(Path.Combine(Mac, "Applications", "Nokcandu.app"));
            Directory.CreateDirectory(Path.GetDirectoryName(helper)!);
            File.WriteAllText(helper, "helper");
        }
        WriteRecipe("pad", "name: Pad\nlaunch:\n  program: C:\\game.exe\nuses:\n  - feature: test-pad\n");
        // the shipped feature without its patch, so no engine is needed
        Directory.CreateDirectory(Path.Combine(Recipes, "features"));
        File.WriteAllText(Path.Combine(Recipes, "features", "controller.yml"), """
            name: Controller
            kind: feature
            environment:
              DYLD_INSERT_LIBRARIES: "{bottle}/nokcandu/nokcandu-rawmouse.dylib"
            """);
        File.WriteAllText(Path.Combine(Recipes, "features", "test-pad.yml"), "name: Test pad\nkind: feature\nuses:\n  - feature: controller\nenvironment:\n  DYLD_INSERT_LIBRARIES: /other.dylib\n");
        var s = Service(runner: new Checking(Wine));
        s.AppFolders = (Mac, Path.Combine(Home, "no-apps"));
        return s;
    }

    /// <summary>Fails a command the way macOS would: when the bottle's helper it inserts isn't there.</summary>
    private sealed class Checking(FakeWineRunner inner) : IWineRunner
    {
        public Task<WineResult> RunAsync(WineCommand c, CancellationToken ct = default)
        {
            foreach (var lib in c.Env.GetValueOrDefault("DYLD_INSERT_LIBRARIES", "").Split(':').Where(l => l.Contains("nokcandu")))
                Assert.True(File.Exists(lib), $"{c} would be ended: {lib} is missing");
            return inner.RunAsync(c, ct);
        }
    }

    [Fact]
    public async Task The_helper_is_there_before_wine_runs_whether_setting_up_running_or_starting()
    {
        var s = Pads();
        var b = await s.CreateAsync("pad", "pad");
        Assert.Equal(BottleStatus.Ready, b.Status);
        var state = ControllerHelper.StateDir(b.Layout);

        Directory.Delete(state, true);
        await s.RunAsync("pad", "probe.exe", []);
        Assert.Contains($"{state}/{ControllerHelper.HelperFile}", Wine.Commands[^1].Env["DYLD_INSERT_LIBRARIES"]);

        Directory.Delete(state, true);
        var r = await s.StartAsync("pad");
        Assert.Null(r.ControllerNote);
        Assert.True(File.Exists(Path.Combine(state, "pad-map")));
    }

    [Fact]
    public async Task Without_nokcandu_the_setup_fails_with_the_install_hint_and_works_once_it_is_installed()
    {
        var s = Pads(installed: false);
        var b = await s.CreateAsync("pad", "pad");
        Assert.Equal(BottleStatus.Failed, b.Status);
        Assert.Empty(Wine.Commands);
        Assert.Contains("Nokcanlaunch", File.ReadAllText(b.Layout.InitLog));

        Assert.Equal(BottleStatus.Ready, (await Pads().InitializeAsync("pad")).Status);
    }

    [Fact]
    public async Task A_run_in_another_prefix_leaves_the_helper_out_but_keeps_other_libraries()
    {
        var s = Pads();
        await s.CreateAsync("pad", "pad");
        await s.RunAsync("pad", "probe.exe", [], new RunOptions { PrefixOverride = Path.Combine(Home, "scratch") });
        Assert.Equal("/other.dylib", Wine.Commands[^1].Env["DYLD_INSERT_LIBRARIES"]);
    }

    [Fact]
    public async Task The_controllers_note_is_its_own_and_not_the_warm_ups()
    {
        var s = Pads();
        await s.CreateAsync("pad", "pad");
        var off = Path.Combine(Mac, "Library", "Application Support", "Nokcandu");
        Directory.CreateDirectory(off);
        File.WriteAllText(Path.Combine(off, "controller-profiles-off"), "");
        var r = await s.StartAsync("pad");
        Assert.Null(r.Note);
        Assert.StartsWith("controller:", r.ControllerNote);
        Assert.DoesNotContain("warm-up", File.ReadAllText(r.LogFile));
    }

    [Fact]
    public async Task Stopping_needs_no_inserted_library()
    {
        var s = Pads();
        var b = await s.CreateAsync("pad", "pad");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(FakeWineProgram)!, "wineserver"), "");
        Directory.Delete(ControllerHelper.StateDir(b.Layout), true);
        Assert.Equal(0, await s.StopAsync("pad"));
        Assert.False(Wine.Commands[^1].Env.ContainsKey("DYLD_INSERT_LIBRARIES"));
    }
}

/// <summary>The controller switch of the app, with the shipped recipes.</summary>
public class ControllerSwitchTests : BottleTestBase
{
    [Theory]
    [InlineData("pragmata-steam")]
    [InlineData("dmc5-steam")]
    [InlineData("overwatch-battlenet")]
    [InlineData("endfield-gryphlink")]
    public async Task On_and_off_leaves_the_bottle_as_it_was(string recipe)
    {
        var s = Service();
        var before = (await s.CreateAsync("mine", recipe)).Config.Settings;
        Assert.Equal(new ControllerState(false, false, true, true), s.ControllerOf("mine"));

        var b = await s.SetControllerAsync("mine", true);
        Assert.Equal((BottleStatus.Ready, "cx-wine-26.3-sdl"), (b.Status, b.Config.Settings.Engine));
        Assert.Equal(new ControllerState(true, false, true, true), s.ControllerOf("mine"));
        Assert.Equal(before.Environment, b.Config.Settings.Environment);       // only the engine: nothing is loaded into the game
        Assert.Equal(before.Patches.Select(p => p.Name), b.Config.Settings.Patches.Select(p => p.Name));

        b = await s.SetControllerAsync("mine", false);
        Assert.Equal(("cx-wine-26.3", before.EngineFingerprint), (b.Config.Settings.Engine, b.Config.Settings.EngineFingerprint));
        Assert.Empty(b.Config.ExtraFeatures);
    }

    [Fact]
    public async Task A_missing_engine_is_known_before_anything_changes()
    {
        await Service().CreateAsync("mine", "pragmata-steam");
        Assert.Equal(new ControllerState(false, false, true, false), Service(wineAvailable: false).ControllerOf("mine"));
    }

    [Fact]
    public async Task Off_also_takes_nokcandus_helper_out_of_the_registry()
    {
        var helper = ControllerHelper.HelperIn(Path.Combine(Home, "mac", "Applications", "Nokcanlaunch.app"));   // its home since 0.17
        Directory.CreateDirectory(Path.GetDirectoryName(helper)!);
        File.WriteAllText(helper, "helper");
        var s = Service();
        s.AppFolders = (Path.Combine(Home, "mac"), Path.Combine(Home, "no-apps"));
        await s.CreateAsync("mine", "dmc5-steam");
        await s.AddFeatureAsync("mine", "controller", ["ds4"]);
        Assert.Equal(BottleStatus.Ready, (await s.InitializeAsync("mine")).Status);
        Assert.Equal(new ControllerState(true, false, true, true), s.ControllerOf("mine"));

        Directory.Delete(Path.Combine(Home, "mac"), true);                     // the app is gone: the bottle's copy goes on working
        Assert.Equal(BottleStatus.Ready, (await s.InitializeAsync("mine")).Status);

        var commands = Wine.Commands.Count;
        var b = await s.SetControllerAsync("mine", false);
        Assert.Empty(b.Config.ExtraFeatures);
        Assert.DoesNotContain("nokcandu", b.Config.Settings.Environment["DYLD_INSERT_LIBRARIES"]);
        // else games a launcher starts would go on loading the helper
        Assert.Contains(Wine.Commands.Skip(commands), c => c.Args is ["reg", "delete", @"HKCU\Environment", "/v", "DYLD_INSERT_LIBRARIES", "/f"]);
    }

    [Fact]
    public async Task Engines_that_always_or_never_can_have_no_switch()
    {
        WriteRecipe("never", "name: Never\nengine: wine-12.0-rc1-arm64\n");
        WriteRecipe("always", "name: Always\nengine: cx-wine-26.3-sdl\n");
        var s = Service();
        await s.CreateAsync("one", "never");
        await s.CreateAsync("two", "always");
        Assert.False(s.ControllerOf("one").Possible);
        Assert.Equal(new ControllerState(true, true, true, true), s.ControllerOf("two"));
    }

    [Fact]
    public void The_connected_controller_is_found_by_its_name()
    {
        const string keyboard = "{\"Product\":\"Apple Internal Keyboard\",\"PrimaryUsage\":6,\"PrimaryUsagePage\":1}\n{\"PrimaryUsage\":5,\"PrimaryUsagePage\":65280,\"Product\":\"PMU tdie1\"}\n";
        Assert.Null(Controllers.NameIn(keyboard));
        Assert.Equal("Stadia", Controllers.NameIn(keyboard + "not json\n{\"PrimaryUsagePage\":1,\"PrimaryUsage\":5,\"Product\":\"Stadia\"}\n"));
    }
}
