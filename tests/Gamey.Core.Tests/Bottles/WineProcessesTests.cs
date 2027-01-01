using Gamey.Core.Bottles;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

public class WineProcessesTests
{
    private const string Home = "/g";
    private const string Prefix = "/g/bottles/bnet/prefix";
    private static readonly (string, string, (ulong, ulong)?)[] Bottles = [("bnet", Prefix, (0x1000001, 0xabc))];

    private static string Ps(params string[] lines) => string.Join('\n', lines);

    [Fact]
    public void Finds_wine_programs_and_ignores_the_rest()
    {
        var procs = WineProcesses.Parse(Ps(
            "  101     1   05:00  0,0  1000 Ss   /e/bin/wineserver -p",
            "  102     1   05:00 12,5 90000 S    C:\\Program Files\\Steam\\steam.exe -silent",
            "  103     1   05:00  0,0  1000 S    /usr/bin/python3 x.py")).ToList();
        Assert.Equal(3, procs.Count);
        Assert.Equal([101, 102], procs.Where(WineProcesses.IsWine).Select(p => p.Pid));
        Assert.Equal(12.5, procs[1].Cpu);
        Assert.StartsWith("C:\\Program Files", procs[1].Command);
    }

    [Fact]
    public void Process_of_a_bottle_with_a_live_wineserver_is_fine()
    {
        var procs = WineProcesses.Parse(Ps(
            "101 1 05:00 0,0 1000 Ss /e/bin/wineserver -p",
            "102 1 05:00 1,0 9000 S C:\\game.exe"));
        var lsof = $"p101\nfcwd\nn/tmp/.wine-501/server-1000001-abc\np102\nf10\nn{Prefix}/drive_c/x.dll\n";
        var r = WineProcesses.Classify(procs, Bottles, lsof, Home);
        Assert.All(r, i => { Assert.False(i.Stray); Assert.Equal("bnet", i.Bottle); });
    }

    [Fact]
    public void Process_that_lost_its_wineserver_is_stray()
    {
        var procs = WineProcesses.Parse(Ps("102 1 05:00 99,0 9000 S C:\\game.exe"));
        var r = WineProcesses.Classify(procs, Bottles, $"p102\nf10\nn{Prefix}/drive_c/x.dll\n", Home);
        var i = Assert.Single(r);
        Assert.True(i.Stray);
        Assert.Equal("bnet", i.Bottle);
    }

    [Fact]
    public void Gameys_wineserver_of_no_known_bottle_is_stray_but_its_unknown_clients_are_spared_while_a_server_lives()
    {
        var procs = WineProcesses.Parse(Ps(
            "101 1 05:00 0,0 1000 Ss /g/engines/e/bin/wineserver -p",
            "102 1 05:00 1,0 9000 S C:\\other.exe"));
        var r = WineProcesses.Classify(procs, Bottles, "p101\nfcwd\nn/tmp/.wine-501/server-9-9\np102\nftxt\nn/g/engines/e/lib/x.so\n", Home);
        Assert.True(r[0].Stray);
        Assert.False(r[1].Stray);
    }

    [Fact]
    public void Gameys_program_with_no_wineserver_at_all_is_stray()
    {
        var r = WineProcesses.Classify(WineProcesses.Parse(Ps("102 1 05:00 1,0 9000 S C:\\other.exe")), Bottles, "p102\nftxt\nn/g/engines/e/lib/x.so\n", Home);
        Assert.True(Assert.Single(r).Stray);
    }

    [Fact]
    public void The_wine_of_other_apps_is_never_stray()
    {
        const string crossover = "/Applications/CrossOver.app/Contents/SharedSupport/CrossOver/bin/wineserver";
        var server = WineProcesses.Classify(WineProcesses.Parse(Ps($"201 1 05:00 0,0 1000 Ss {crossover}", "202 1 05:00 1,0 9000 S C:\\their.exe")),
            Bottles, "p201\nfcwd\nn/tmp/.wine-501/server-7-7\np202\nftxt\nn/Applications/CrossOver.app/x.so\n", Home);
        Assert.Equal(2, server.Count);
        Assert.All(server, i => { Assert.False(i.Stray); Assert.Equal("not Gamey's", i.Reason); });
        // without any wineserver too
        Assert.False(Assert.Single(WineProcesses.Classify(WineProcesses.Parse(Ps("202 1 05:00 1,0 9000 S C:\\their.exe")), Bottles, "p202\nf3\nn/Users/me/x\n", Home)).Stray);
        // and their server doesn't hide a leftover of ours
        var mixed = WineProcesses.Classify(WineProcesses.Parse(Ps($"201 1 05:00 0,0 1000 Ss {crossover}", "102 1 05:00 1,0 9000 S C:\\game.exe")),
            Bottles, $"p201\nfcwd\nn/tmp/.wine-501/server-7-7\np102\nf10\nn{Prefix}/drive_c/x.dll\n", Home);
        Assert.Equal([102], mixed.Where(i => i.Stray).Select(i => i.Proc.Pid));
    }

    [Fact]
    public void Nothing_is_stray_when_lsof_or_stat_say_nothing()
    {
        var procs = WineProcesses.Parse(Ps(
            "101 1 05:00 0,0 1000 Ss /g/engines/e/bin/wineserver -p",
            "102 1 05:00 1,0 9000 S C:\\game.exe")).ToList();
        Assert.All(WineProcesses.Classify(procs, Bottles, "", Home), i => Assert.False(i.Stray));
        // the server's folder is missing, the game's files are there
        Assert.All(WineProcesses.Classify(procs, Bottles, $"p102\nf10\nn{Prefix}/x\n", Home), i => Assert.False(i.Stray));
        // the bottle's folder id couldn't be read, so this server may be its server
        Assert.All(WineProcesses.Classify(procs, [("bnet", Prefix, null)], $"p101\nfcwd\nn/tmp/.wine-501/server-1000001-abc\np102\nf10\nn{Prefix}/x\n", Home), i => Assert.False(i.Stray));
    }

    [Theory]
    [InlineData("/Volumes/My Drive/Gamey/engines/e/bin/wineserver -p", true, "/Volumes/My Drive/Gamey/engines/e/bin/wineserver")]
    [InlineData("/e/bin/wine C:\\x.exe /a", true, "/e/bin/wine")]
    [InlineData("wineserver -f", true, "wineserver")]
    [InlineData("/usr/bin/vim /e/bin/wineserver", false, "/usr/bin/vim")]
    [InlineData("/e/bin/winecfg", false, "/e/bin/winecfg")]
    public void Wine_is_found_in_folders_with_spaces(string command, bool wine, string path)
    {
        var p = new WineProc(1, 1, "", 0, 0, "S", command);
        Assert.Equal((wine, path), (WineProcesses.IsWine(p), p.ProgramPath));
    }

    [Theory]
    [InlineData(@"C:\Program Files\Steam\steam.exe -silent", true)]
    [InlineData(@".\crs-handler.exe --no-upload-annotations", true)]   // Stellar Blade's crash reporter
    [InlineData(@"..\a\b.exe", true)]
    [InlineData("Game.EXE", true)]
    [InlineData("start.exe /exec winecfg -v", true)]
    [InlineData("mono foo.exe", false)]
    [InlineData("./tool.exe", false)]
    [InlineData("/usr/bin/x.exe", false)]
    [InlineData("sleep 60", false)]
    public void Windows_programs_are_found_however_they_were_started(string command, bool wine) =>
        Assert.Equal(wine, WineProcesses.IsWine(new WineProc(1, 1, "", 0, 0, "S", command)));

    [Fact]
    public void Zombies_are_listed_but_never_marked_for_killing_and_own_pid_is_skipped()
    {
        var procs = WineProcesses.Parse(Ps(
            "102 1 05:00 0,0 0 Z C:\\dead.exe",
            "103 1 05:00 0,0 1000 S C:\\me.exe"));
        var r = WineProcesses.Classify(procs, Bottles, $"p102\nf1\nn{Home}/x\n", Home, new HashSet<int> { 103 });
        var i = Assert.Single(r);
        Assert.False(i.Stray);
        Assert.Equal(102, i.Proc.Pid);
    }

    [Fact]
    public void Leftovers_are_the_wine_programs_with_files_in_this_prefix_but_never_a_wineserver()
    {
        var procs = WineProcesses.Parse(Ps(
            "101 1 05:00 0,0 1 S /usr/bin/zsh",
            "300 1 05:00 0,0 1 Ss /g/bin/wineserver",
            "400 1 05:00 0,0 1 S Z:\\Volumes\\dl\\Setup.exe",
            "500 1 05:00 0,0 1 S C:\\HYP.exe --disable-gpu",
            "600 1 05:00 0,0 1 S C:\\steam.exe"));
        var lsof = "p101\nf1\nn/G/pp/prefix/a\np300\nf1\nn/G/pp/prefix/system.reg\np400\nf1\nn/G/pp/prefix-other/x\np500\nfcwd\nn/G/pp/prefix/drive_c\np600\nf1\nn/G/steam/x\n";
        Assert.Equal([500], WineProcesses.Leftovers(procs, lsof, ["/G/pp/prefix"]));
        Assert.Equal([500, 600], WineProcesses.Leftovers(procs, lsof, ["/G/pp/prefix", "/G/steam/"]));
    }

    [Fact]
    public void Stop_also_finds_a_program_started_with_a_relative_path()
    {
        var procs = WineProcesses.Parse(Ps(@"700 1 14:55:00 149,1 2000 R .\crs-handler.exe --no-upload-annotations"));
        Assert.Equal([700], WineProcesses.Leftovers(procs, "p700\nfcwd\nn/G/steam/steamapps/common/StellarBlade\n", ["/G/pp/prefix", "/G/steam"]));
    }

    // What is left of a program whose drive was unplugged: no file of the bottle, only its wineserver's folder on the Mac's own disk.
    private static string InServerFolder(int pid, string server) => $"p{pid}\nftxt\nn/private/tmp/.wine-501/{server}/tmpmap-9201804c\n";

    [Fact]
    public void A_program_belongs_to_the_bottle_whose_wineserver_folder_it_has_files_in()
    {
        var procs = WineProcesses.Parse(Ps("102 1 05:00 0,0 580 S start.exe /exec winecfg -v")).ToList();
        var i = Assert.Single(WineProcesses.Classify(procs, Bottles, InServerFolder(102, "server-1000001-abc"), Home));
        Assert.Equal(("bnet", true, "its wineserver is gone"), (i.Bottle, i.Stray, i.Reason));

        // another Wine prefix, maybe of another app
        i = Assert.Single(WineProcesses.Classify(procs, Bottles, InServerFolder(102, "server-1000001-abcd"), Home));
        Assert.Equal((null, false), (i.Bottle, i.Stray));
    }

    [Theory]
    [InlineData("p101\nfcwd\nn/private/tmp/.wine-501/server-1000001-abc\n")]
    [InlineData("p101\nf5\nn/private/tmp/.wine-501/server-1000001-abc/lock\n")]   // its working folder can't be read
    public void Nothing_is_stray_while_the_bottles_wineserver_runs(string server)
    {
        var procs = WineProcesses.Parse(Ps(
            "101 1 05:00 0,0 1000 Ss /e/bin/wineserver -p",
            "102 1 05:00 0,0 580 S start.exe /exec winecfg -v"));
        var r = WineProcesses.Classify(procs, Bottles, server + InServerFolder(102, "server-1000001-abc"), Home);
        Assert.All(r, i => Assert.Equal(("bnet", false, "running"), (i.Bottle, i.Stray, i.Reason)));
    }

    [Fact]
    public void Leftovers_are_also_found_by_the_bottles_wineserver_folder()
    {
        var procs = WineProcesses.Parse(Ps(
            "102 1 05:00 0,0 580 S start.exe /exec winecfg -v",
            "103 1 05:00 0,0 580 S C:\\their.exe",
            "104 1 05:00 0,0 580 S /usr/bin/zsh")).ToList();
        var lsof = InServerFolder(102, "server-1000001-abc") + InServerFolder(103, "server-1000001-abcd") + InServerFolder(104, "server-1000001-abc");
        Assert.Equal([102], WineProcesses.Leftovers(procs, lsof, [Prefix], new HashSet<string> { "server-1000001-abc" }));
        Assert.Empty(WineProcesses.Leftovers(procs, lsof, [Prefix]));
    }

    [Fact]
    public async Task For_real_a_stopped_bottle_leaves_no_program_behind_and_others_go_on()
    {
        var root = Directory.CreateTempSubdirectory("gamey-leftovers-").FullName;
        try
        {
            var prefix = Directory.CreateDirectory(Path.Combine(root, "prefix")).FullName;
            var id = Gamey.Core.Util.Proc.Run("/usr/bin/stat", ["-f", "%d %i", prefix]).Stdout.Trim().Split(' ').Select(ulong.Parse).ToArray();
            string MappedFile(string server)
            {
                var dir = Directory.CreateDirectory(Path.Combine(root, ".wine-501", server)).FullName;
                File.WriteAllText(Path.Combine(dir, "tmpmap-1"), "");
                return Path.Combine(dir, "tmpmap-1");
            }
            System.Diagnostics.Process Run(string name, string openFile) =>
                System.Diagnostics.Process.Start("/bin/bash", ["-c", "exec 3<\"$1\"; exec -a \"$0\" /bin/sleep 60", name, openFile]);

            using var left = Run(@".\crs-handler.exe", MappedFile(RunningBottles.ServerDirName(id[0], id[1])));
            using var other = Run("start.exe", MappedFile(RunningBottles.ServerDirName(id[0], id[1] + 1)));
            try
            {
                await Task.Delay(300);   // let the shells become the programs
                Assert.Equal([left.Id], await WineProcesses.KillLeftoversAsync([prefix, Path.Combine(root, "no-such-folder")]));
                Assert.True(left.WaitForExit(2000));
                Assert.False(other.HasExited);
            }
            finally { foreach (var p in new[] { left, other }) if (!p.HasExited) p.Kill(); }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Kill_ends_a_program_and_one_that_ignores_the_polite_request()
    {
        using var sleep = System.Diagnostics.Process.Start("/bin/sleep", "60");
        using var stubborn = System.Diagnostics.Process.Start("/bin/sh", ["-c", "trap '' TERM; while :; do sleep 0.2; done"]);
        await Task.Delay(300);   // let the shell set its trap
        Assert.Equal([sleep.Id, stubborn.Id], await WineProcesses.KillAsync([sleep.Id, stubborn.Id, sleep.Id]));
        Assert.True(sleep.WaitForExit(2000) && stubborn.WaitForExit(2000));
        Assert.Empty(await WineProcesses.KillAsync([]));
    }
}
