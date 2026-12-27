using Gamey.Core.Bottles;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

public class WineProcessesTests
{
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
        var r = WineProcesses.Classify(procs, Bottles, lsof);
        Assert.All(r, i => { Assert.False(i.Stray); Assert.Equal("bnet", i.Bottle); });
    }

    [Fact]
    public void Process_that_lost_its_wineserver_is_stray()
    {
        var procs = WineProcesses.Parse(Ps("102 1 05:00 99,0 9000 S C:\\game.exe"));
        var r = WineProcesses.Classify(procs, Bottles, $"p102\nf10\nn{Prefix}/drive_c/x.dll\n");
        var i = Assert.Single(r);
        Assert.True(i.Stray);
        Assert.Equal("bnet", i.Bottle);
    }

    [Fact]
    public void Wineserver_of_no_known_bottle_is_stray_but_unknown_clients_are_spared_while_a_server_lives()
    {
        var procs = WineProcesses.Parse(Ps(
            "101 1 05:00 0,0 1000 Ss /e/bin/wineserver -p",
            "102 1 05:00 1,0 9000 S C:\\other.exe"));
        var r = WineProcesses.Classify(procs, Bottles, "p101\nfcwd\nn/tmp/.wine-501/server-9-9\n");
        Assert.True(r[0].Stray);
        Assert.False(r[1].Stray);
    }

    [Fact]
    public void Unknown_wine_process_with_no_wineserver_at_all_is_stray()
    {
        var r = WineProcesses.Classify(WineProcesses.Parse(Ps("102 1 05:00 1,0 9000 S C:\\other.exe")), Bottles, "");
        Assert.True(Assert.Single(r).Stray);
    }

    [Fact]
    public void Zombies_are_listed_but_never_marked_for_killing_and_own_pid_is_skipped()
    {
        var procs = WineProcesses.Parse(Ps(
            "102 1 05:00 0,0 0 Z C:\\dead.exe",
            "103 1 05:00 0,0 1000 S C:\\me.exe"));
        var r = WineProcesses.Classify(procs, Bottles, "", new HashSet<int> { 103 });
        var i = Assert.Single(r);
        Assert.False(i.Stray);
        Assert.Equal(102, i.Proc.Pid);
    }
}
