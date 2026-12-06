using Gamey.Core.Bottles;

namespace Gamey.Core.Tests.Bottles;

public class BottleRunTests : BottleTestBase
{
    private async Task<BottleService> ReadyBottle()
    {
        var s = Service();
        await s.CreateAsync("Run test", "overwatch-battlenet");
        return s;
    }

    [Fact]
    public async Task Runs_the_program_with_the_bottles_environment_and_prefix()
    {
        var s = await ReadyBottle();
        Wine.Commands.Clear();
        var r = await s.RunAsync("run-test", "probe.exe", ["--fast"]);

        Assert.Equal(0, r.ExitCode);
        var cmd = Assert.Single(Wine.Commands);
        Assert.Equal(["probe.exe", "--fast"], cmd.Args);
        Assert.Equal(s.Get("run-test").Layout.Prefix, cmd.Env["WINEPREFIX"]);
        Assert.Equal("1", cmd.Env["WINEMSYNC"]);
        Assert.True(File.Exists(r.LogFile));
    }

    [Fact]
    public async Task Does_not_suppress_mono_and_gecko_outside_of_setup()
    {
        var s = await ReadyBottle();
        Wine.Commands.Clear();
        await s.RunAsync("run-test", "probe.exe", []);
        var overrides = Wine.Commands[0].Env.GetValueOrDefault("WINEDLLOVERRIDES") ?? "";
        Assert.DoesNotContain("mscoree", overrides);
    }

    [Fact]
    public async Task Extra_environment_wins_over_the_recipe()
    {
        var s = await ReadyBottle();
        Wine.Commands.Clear();
        await s.RunAsync("run-test", "probe.exe", [], new RunOptions { ExtraEnvironment = new Dictionary<string, string> { ["WINEMAC_MOUSELOOK"] = "" } });
        Assert.Equal("", Wine.Commands[0].Env["WINEMAC_MOUSELOOK"]);
    }

    [Fact]
    public async Task A_run_in_another_prefix_leaves_the_bottles_wine_dlls_alone()
    {
        // endfield-gryphlink uses metalfx-dlss, whose nvngx.dll exists only in the engine with D3DMetal merged in;
        // a test's plain-Wine control runs in a scratch prefix and must neither need it nor relink the bottle.
        var s = Service();
        await s.CreateAsync("Scratch test", "endfield-gryphlink");
        var scratch = Directory.CreateTempSubdirectory("gamey-scratch").FullName;
        Wine.Commands.Clear();

        var r = await s.RunAsync("scratch-test", "probe.exe", [], new RunOptions { PrefixOverride = scratch });

        Assert.Equal(0, r.ExitCode);
        Assert.Equal(scratch, Assert.Single(Wine.Commands).Env["WINEPREFIX"]);
        Assert.False(Directory.Exists(WineDllLinks.Root(s.Get("scratch-test").Layout)));
        Directory.Delete(scratch, true);
    }

    [Fact]
    public async Task Refuses_a_bottle_that_is_not_ready()
    {
        var s = Service(wineAvailable: false);
        await s.CreateAsync("Run test", "overwatch-battlenet");
        var ex = await Assert.ThrowsAsync<BottleException>(() => s.RunAsync("run-test", "probe.exe", []));
        Assert.Contains("isn't ready", ex.Message);
    }
}

public class BottleSetupNeedsInstallerTests : BottleTestBase
{
    [Fact]
    public async Task A_new_bottle_needs_its_installer_until_the_program_it_starts_exists()
    {
        var s = Service();
        await s.CreateAsync("Fresh", "overwatch-battlenet");
        var bottle = s.Get("fresh");
        Assert.True(BottleSetup.NeedsInstaller(bottle));

        var program = bottle.Config.Settings.Launch.Program!;
        var path = Path.Combine(bottle.Layout.Prefix, "drive_c", program[3..].Replace('\\', '/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "installed");
        Assert.False(BottleSetup.NeedsInstaller(s.Get("fresh")));
    }

    [Fact]
    public async Task A_recipe_without_an_installer_never_asks_for_one()
    {
        WriteRecipe("no-installer", "name: No installer\nkind: recipe\nengine: cx-wine-26.3\nlaunch:\n  program: C:\\Game\\Game.exe\n");
        var s = Service();
        await s.CreateAsync("Plain", "no-installer");
        Assert.False(BottleSetup.NeedsInstaller(s.Get("plain")));
    }
}
