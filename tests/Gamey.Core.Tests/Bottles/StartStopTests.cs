using Gamey.Core.Bottles;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

public class StartStopTests : BottleTestBase
{
    private async Task<Bottle> Bottle() => await Service().CreateAsync("bnet", "overwatch-battlenet");

    [Fact]
    public async Task Start_without_a_program_runs_the_recipes_own_entry_in_the_background()
    {
        var bottle = await Bottle();
        Wine.Commands.Clear();
        var r = await Service().StartAsync("bnet");

        var cmd = Assert.Single(Wine.Commands);
        Assert.Equal(FakeWineProgram, cmd.Program);
        Assert.Equal(@"C:\Program Files (x86)\Battle.net\Battle.net.exe", cmd.Args[0]);
        Assert.Contains("--use-angle=swiftshader", cmd.Args);                       // the recipe's launch flags, not the installer's defaults
        Assert.Equal("--exec=launch Pro", cmd.Args[^1]);
        Assert.Equal(bottle.Layout.Prefix, cmd.Env["WINEPREFIX"]);
        Assert.Equal("1", cmd.Env["WINEMSYNC"]);
        Assert.Equal(r.LogFile, cmd.DetachLog);                                      // started detached, writing to the log
        Assert.Equal(4242, r.Pid);
        Assert.StartsWith(bottle.Layout.Logs, r.LogFile);
        Assert.Contains("Battle.net.exe", File.ReadAllText(r.LogFile));
    }

    [Fact]
    public async Task Start_with_a_program_uses_only_what_was_asked()
    {
        await Bottle();
        Wine.Commands.Clear();
        await Service().StartAsync("bnet", @"C:\Tools\x.exe", ["--a", "b"]);
        Assert.Equal(new[] { @"C:\Tools\x.exe", "--a", "b" }, Assert.Single(Wine.Commands).Args);

        Wine.Commands.Clear();
        await Service().StartAsync("bnet", @"C:\Tools\y.exe");
        Assert.Equal(new[] { @"C:\Tools\y.exe" }, Assert.Single(Wine.Commands).Args);   // the recipe's arguments belong to the recipe's program
    }

    [Fact]
    public async Task A_bottle_without_an_entry_says_what_to_do()
    {
        WriteRecipe("bare", "name: Bare\n");
        await Service().CreateAsync("bare", "bare");
        var ex = await Assert.ThrowsAsync<BottleException>(() => Service().StartAsync("bare"));
        Assert.Contains("gamey start bare <program.exe>", ex.Message);
    }

    [Fact]
    public async Task Stop_asks_the_engines_wineserver_to_kill_in_this_prefix()
    {
        var bottle = await Bottle();
        var server = Path.Combine(Path.GetDirectoryName(FakeWineProgram)!, "wineserver");
        File.WriteAllText(server, "");
        Wine.Commands.Clear();
        await Service().StopAsync("bnet");
        var cmd = Assert.Single(Wine.Commands);
        Assert.Equal(server, cmd.Program);
        Assert.Equal(new[] { "-k" }, cmd.Args);
        Assert.Equal(bottle.Layout.Prefix, cmd.Env["WINEPREFIX"]);
        Assert.Null(cmd.DetachLog);
    }

    [Fact]
    public async Task Stop_without_a_wineserver_is_a_clear_error()
    {
        await Bottle();
        await Assert.ThrowsAsync<BottleException>(() => Service().StopAsync("bnet"));
    }

    [Fact]
    public async Task A_program_starts_in_the_bottles_folder_unless_the_bottle_uses_start_in_program_folder()
    {
        var plain = await Bottle();
        Directory.CreateDirectory(Path.Combine(plain.Layout.DriveC, "Tools"));
        Wine.Commands.Clear();
        await Service().StartAsync("bnet", @"C:\Tools\x.exe");
        Assert.Equal(plain.Layout.Root, Assert.Single(Wine.Commands).WorkDir);          // the default for every bottle

        WriteRecipe("cwd-game", "name: Cwd game\nuses:\n  - feature: start-in-program-folder\n");
        var own = await Service().CreateAsync("cwd", "cwd-game");
        Directory.CreateDirectory(Path.Combine(own.Layout.DriveC, "Games", "G"));
        Wine.Commands.Clear();
        await Service().StartAsync("cwd", @"C:\Games\G\g.exe");
        Assert.Equal(Path.Combine(own.Layout.DriveC, "Games", "G"), Assert.Single(Wine.Commands).WorkDir);
    }

}

public class DetachScriptTests
{
    [Fact]
    public void The_shell_gets_the_DYLD_variables_back_because_macOS_strips_them_from_system_shells()
    {
        var script = ProcessWineRunner.DetachScript(new Dictionary<string, string>
        {
            ["DYLD_FALLBACK_LIBRARY_PATH"] = "/e/lib/external:/e/lib:/usr/lib",
            ["WINEPREFIX"] = "/p",
        });
        Assert.StartsWith("trap '' HUP; export DYLD_FALLBACK_LIBRARY_PATH='/e/lib/external:/e/lib:/usr/lib'; ", script);
        Assert.DoesNotContain("WINEPREFIX", script);                              // only DYLD_* is lost, so only DYLD_* is restored
        Assert.EndsWith("& echo $!", script);
        Assert.Contains(">>\"$log\"", script);
    }

    [Fact]
    public void The_program_runs_in_its_own_session_so_it_outlives_the_terminal_or_task_that_started_it()
        => Assert.Contains("POSIX::setsid(); $SIG{HUP} = 'DEFAULT'; exec @ARGV' \"$@\"", ProcessWineRunner.DetachScript(new Dictionary<string, string>()));

    [Fact]
    public void The_DYLD_values_also_travel_under_another_name_because_perl_loses_them_and_puts_them_back()
    {
        var script = ProcessWineRunner.DetachScript(new Dictionary<string, string> { ["DYLD_FALLBACK_LIBRARY_PATH"] = "/e/lib" });
        Assert.Contains("export GAMEY_KEEP_DYLD_FALLBACK_LIBRARY_PATH='/e/lib'; ", script);
        Assert.Contains("/^GAMEY_KEEP_(DYLD_.+)$/", script);
        Assert.Contains("$ENV{$1} = delete $ENV{$_}", script);
    }

    [Fact]
    public void Quotes_in_a_value_cannot_break_out_of_the_script()
    {
        var script = ProcessWineRunner.DetachScript(new Dictionary<string, string> { ["DYLD_LIBRARY_PATH"] = "/it's; rm -rf x" });
        Assert.Contains("export DYLD_LIBRARY_PATH='/it'\\''s; rm -rf x'; ", script);
    }

    [Fact]
    public void Without_DYLD_variables_the_script_is_just_the_launch()
        => Assert.Contains("log=$1; shift;", ProcessWineRunner.DetachScript(new Dictionary<string, string> { ["A"] = "b" }));

    [Fact]
    public async Task For_real_the_program_leads_its_own_session_has_its_DYLD_values_and_hears_a_hangup()
    {
        var dir = Directory.CreateTempSubdirectory("gamey-detach").FullName;
        try
        {
            // a small program of our own: macOS strips DYLD_* only from its own programs
            var source = Path.Combine(dir, "p.c");
            File.WriteAllText(source, """
                #include <signal.h>
                #include <stdio.h>
                #include <stdlib.h>
                #include <unistd.h>
                int main(int c, char **v) {
                  struct sigaction a; sigaction(SIGHUP, 0, &a);
                  const char *d = getenv("DYLD_FALLBACK_LIBRARY_PATH");
                  printf("leader=%d dyld=%s kept=%d hup=%d arg=%s\n", getsid(0) == getpid(), d ? d : "-", getenv("GAMEY_KEEP_DYLD_FALLBACK_LIBRARY_PATH") != 0, a.sa_handler == SIG_DFL, v[1]);
                  return 0;
                }
                """);
            var program = Path.Combine(dir, "p");
            var built = await Gamey.Core.Util.Proc.RunAsync("/usr/bin/xcrun", ["clang", source, "-o", program]);
            Assert.True(built.Ok, built.Stderr);
            var log = Path.Combine(dir, "out.log");

            var r = await new ProcessWineRunner().RunAsync(new WineCommand(program, ["it's a b"], new Dictionary<string, string> { ["DYLD_FALLBACK_LIBRARY_PATH"] = "/x y:/usr/lib" }, dir, log));

            Assert.Equal(0, r.ExitCode);
            Assert.Matches("^pid [0-9]+$", r.Output);
            for (var i = 0; i < 100 && !(File.Exists(log) && File.ReadAllText(log).Contains('\n')); i++) await Task.Delay(50);
            Assert.Equal("leader=1 dyld=/x y:/usr/lib kept=0 hup=1 arg=it's a b\n", File.ReadAllText(log));
        }
        finally { Directory.Delete(dir, true); }
    }
}
