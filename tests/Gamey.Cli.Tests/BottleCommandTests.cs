using Gamey.Core.Bottles;

namespace Gamey.Cli.Tests;

public class BottleCommandTests : CliTestBase
{
    private static WineProcInfo Process(int pid, string? bottle, bool stray) =>
        new(new WineProc(pid, 1, "05:00", 1.5, 2048, "S", @"C:\Game\Game.exe"), bottle, stray, stray ? "its wineserver is gone" : "running");

    [Fact]
    public async Task A_bottle_from_create_to_delete()
    {
        await Bottle("My Game");
        Assert.Contains("my-game", (await Ok("bottle", "list")).Out);
        Assert.Contains("recipe: plain", (await Ok("bottle", "show", "my-game")).Out);
        Assert.Contains("nothing changed", (await Ok("bottle", "refresh", "my-game")).Out);
        Assert.Contains("Ready", (await Ok("bottle", "init", "my-game")).Out, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nothing to verify", (await Ok("bottle", "verify", "my-game")).Out);
        await Ok("bottle", "recreate", "my-game", "--yes");
        await Ok("bottle", "delete", "my-game", "--yes");
        Assert.Contains("No bottles yet", (await Ok("bottle", "list")).Out);
    }

    [Fact]
    public async Task Delete_asks_first()
    {
        await Bottle();
        var stdin = Console.In;
        try
        {
            Console.SetIn(new StringReader("n\n"));
            Assert.Equal(1, (await Gamey("bottle", "delete", "g")).Exit);
            Assert.True(File.Exists(Service().Get("g").Layout.ConfigFile));
            Console.SetIn(new StringReader("y\n"));
            await Ok("bottle", "delete", "g");
            Assert.Empty(Service().List());
        }
        finally { Console.SetIn(stdin); }
    }

    [Fact]
    public async Task Recreate_asks_before_it_wipes()
    {
        await Bottle();
        var game = Path.Combine(Service().Get("g").Layout.DriveC, "Game", "Game.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(game)!);
        File.WriteAllText(game, "");
        var stdin = Console.In;
        try
        {
            foreach (var answer in new[] { "n\n", "\n", "" })   // no, just Enter, nobody there to answer
            {
                Console.SetIn(new StringReader(answer));
                var r = await Gamey("bottle", "recreate", "g");
                Assert.Equal(1, r.Exit);
                Assert.Contains("nothing was changed", r.Out);
                Assert.True(File.Exists(game));
            }
            Console.SetIn(new StringReader("yes\n"));
            await Ok("bottle", "recreate", "g");
            Assert.False(File.Exists(game));
        }
        finally { Console.SetIn(stdin); }
        Assert.DoesNotContain("[y/N]", (await Fails("no bottle called 'nope'", "bottle", "recreate", "nope")).Out);
    }

    [Fact]
    public async Task A_feature_and_a_debug_tag_for_one_bottle_go_on_and_off()
    {
        await Bottle();
        File.WriteAllText(Path.Combine(Recipes, "features", "fx.yml"),
            "name: Fx\nkind: feature\noptions:\n  a:\n    environment: { FX_A: \"1\" }\n  b:\n    environment: { FX_B: \"1\" }\ndebug:\n  talk:\n    description: Talks.\n    environment: { FX_TALK: \"1\" }\n");

        var on = await Ok("bottle", "feature", "add", "g", "fx", "--option", "a", "--option", "b");
        Assert.Contains("Feature 'fx' is on for 'g' only.", on.Out);
        Assert.Equal("1", Service().Get("g").Config.Settings.Environment["FX_B"]);
        Assert.Contains("fx:talk", (await Ok("bottle", "debug", "on", "g", "fx:talk")).Out);
        Assert.Equal("1", Service().Get("g").Config.Settings.Environment["FX_TALK"]);
        Assert.Contains("no debug tags on", (await Ok("bottle", "debug", "off", "g", "talk")).Out);
        await Ok("bottle", "feature", "remove", "g", "fx");
        Assert.Empty(Service().Get("g").Config.ExtraFeatures);
        await Fails("isn't switched on", "bottle", "feature", "remove", "g", "fx");
        await Fails("Name at least one debug tag", "bottle", "debug", "on", "g");
    }

    [Fact]
    public async Task Start_takes_the_recipes_program_a_path_or_a_pinned_name()
    {
        await Bottle();
        var r = await Ok("start", "g", "--env", "A=1", "--env", "B=x=y", "--wine-debug", "+loaddll");
        Assert.Contains("process 4242", r.Out);
        Assert.Equal([@"C:\Game\Game.exe", "--own"], Wine.Commands[^1].Args);
        Assert.Equal(("1", "x=y", "+loaddll"), (Wine.Commands[^1].Env["A"], Wine.Commands[^1].Env["B"], Wine.Commands[^1].Env["WINEDEBUG"]));

        await Ok("start", "g", @"C:\Tools\t.exe", "--args", "-a  -b");
        Assert.Equal([@"C:\Tools\t.exe", "-a", "-b"], Wine.Commands[^1].Args);

        var tool = Path.Combine(Service().Get("g").Layout.DriveC, "Program Files", "Tool", "tool.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(tool)!);
        File.WriteAllText(tool, "");
        await Ok("pin", "g", "2", "--name", "Mine");
        await Ok("start", "g", "mine");
        Assert.Equal([@"C:\Program Files\Tool\tool.exe"], Wine.Commands[^1].Args);
        Assert.Contains("Unpinned", (await Ok("unpin", "g", "Mine")).Out);
        Assert.Contains("wasn't pinned", (await Ok("unpin", "g", "Mine")).Out);
        await Fails("NAME=value", "start", "g", "--env", "A");
    }

    [Fact]
    public async Task Run_passes_everything_after_the_program_on_and_prints_its_output()
    {
        await Bottle();
        var r = await Ok("run", "--env", "A=1", "g", "probe.exe", "--env", "--json");
        Assert.Equal(["probe.exe", "--env", "--json"], Wine.Commands[^1].Args);
        Assert.Equal("1", Wine.Commands[^1].Env["A"]);
        Assert.StartsWith("ok: ", r.Out);
        Assert.Contains("exit code 0", r.Error);
    }

    [Fact]
    public async Task Stop_closes_the_bottle()
    {
        await Bottle();
        await Fails("Couldn't find wineserver", "stop", "g");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(FakeWineProgram)!, "wineserver"), "");
        Assert.Contains("Closed everything running in 'g'", (await Ok("stop", "g")).Out);
        Assert.Equal(["-k"], Wine.Commands[^1].Args);
        Assert.Empty(Killed);
    }

    [Fact]
    public async Task Ps_lists_and_only_kills_strays_and_only_when_asked()
    {
        Assert.Contains("No Wine processes", (await Ok("ps")).Out);
        Processes.AddRange([Process(11, "g", false), Process(12, "g", true), Process(13, null, false)]);

        Assert.Contains("1 stray process(es)", (await Ok("ps")).Out);
        Assert.Contains("Would close 1", (await Ok("ps", "--kill", "--dry-run")).Out);
        Assert.Empty(Killed);

        Assert.Contains("Closed 1 of 1", (await Ok("ps", "--kill")).Out);
        Assert.Equal([12], Killed);

        KillWorks = false;
        Assert.Equal(1, (await Gamey("ps", "--kill")).Exit);
    }

    [Fact]
    public async Task Ps_json_stays_json_when_it_kills()
    {
        Processes.AddRange([Process(11, "g", false), Process(12, "g", true)]);
        var r = await Ok("ps", "--json", "--kill");
        Assert.Equal([11, 12], r.Json.AsArray().Select(p => (int)p!["pid"]!));
        Assert.Equal([false, true], r.Json.AsArray().Select(p => (bool)p!["stray"]!));
        Assert.Contains("Closed 1 of 1", r.Error);
    }

    [Fact]
    public async Task Stop_all_sweeps_the_strays()
    {
        Processes.AddRange([Process(12, "g", true), Process(13, null, false)]);
        var r = await Ok("stop", "--all");
        Assert.Contains("No bottle is running", r.Out);
        Assert.Equal([12], Killed);
    }
}
