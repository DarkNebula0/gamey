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
    public async Task Refuses_a_bottle_that_is_not_ready()
    {
        var s = Service(wineAvailable: false);
        await s.CreateAsync("Run test", "overwatch-battlenet");
        var ex = await Assert.ThrowsAsync<BottleException>(() => s.RunAsync("run-test", "probe.exe", []));
        Assert.Contains("isn't ready", ex.Message);
    }
}
