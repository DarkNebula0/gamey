using Gamey.Core.Bottles;
using Gamey.Core.Warmup;

namespace Gamey.Core.Tests.Bottles;

public class BottleWarmupTests : BottleTestBase
{
    /// <summary>Plays the helper: reads its arguments the way the real one does and writes the result file for its shard.</summary>
    private sealed class HelperRunner(FakeWineRunner inner, bool writeResults = true) : IWineRunner
    {
        public List<WineCommand> HelperRuns { get; } = new();
        public Task<WineResult> RunAsync(WineCommand command, CancellationToken ct = default)
        {
            if (command.Args.Count == 7 && command.Args[0].EndsWith("Endfield.exe"))
            {
                HelperRuns.Add(command);
                if (writeResults)
                {
                    int shard = int.Parse(command.Args[3]), shards = int.Parse(command.Args[4]);
                    var lines = File.ReadLines(Path.Combine(WarmupHelper.UnixPath(command.Args[1]), WarmupPlanner.PlanFile)).Count();
                    var mine = Enumerable.Range(0, lines).Count(i => i % shards == shard);
                    File.WriteAllText(WarmupHelper.UnixPath(command.Args[6]), $"ok={mine}\nmissing=0\nrtfail=0\nfailed=0\nrecorded={lines}\nshard={mine}\nseconds=2.5\n");
                }
            }
            return inner.RunAsync(command, ct);
        }
    }

    /// <summary>A mingw compiler that "builds" by creating the output file, so the test needs neither a toolchain nor Wine.</summary>
    private void FakeMingw()
    {
        var bin = Path.Combine(Home, "toolchains", "llvm-mingw-test", "bin");
        Directory.CreateDirectory(bin);
        foreach (var name in new[] { "x86_64-w64-mingw32-clang", "x86_64-w64-mingw32-clang++" })
        {
            var p = Path.Combine(bin, name);
            File.WriteAllText(p, "#!/bin/sh\nwhile [ $# -gt 0 ]; do if [ \"$1\" = -o ]; then : > \"$2\"; fi; shift; done\n");
            File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private async Task<(BottleService Service, HelperRunner Runner, string PlanDir)> ReadyBottle(int pipelines)
    {
        FakeMingw();
        var runner = new HelperRunner(Wine);
        var s = Service(runner: runner);
        await s.CreateAsync("Warm test", "overwatch-battlenet");
        var planDir = Path.Combine(BottleService.WarmupDir(s.Get("warm-test")), "plan");
        Directory.CreateDirectory(planDir);
        File.WriteAllLines(Path.Combine(planDir, WarmupPlanner.PlanFile), Enumerable.Range(0, pipelines).Select(i => $"{i:x16}\t{i:x16}\t28,0,0,0,0,0,0,0,0\t-\t-\t0"));
        return (s, runner, planDir);
    }

    [Fact]
    public async Task Replays_the_plan_in_parts_one_process_at_a_time_under_the_games_name()
    {
        var (s, runner, _) = await ReadyBottle(25000);
        var progress = new List<WarmupProgress>();
        var summary = await s.ReplayPlanAsync("warm-test", "Endfield.exe", jobs: 8, new Progress<WarmupProgress>(progress.Add));

        Assert.Equal(3, summary.Shards);
        Assert.Equal(3, runner.HelperRuns.Count);
        Assert.Equal(25000, summary.Compiled);
        Assert.Equal(0, summary.Failed);
        var first = runner.HelperRuns[0];
        Assert.EndsWith(Path.Combine("warmup", "run", "warm-test", "Endfield.exe"), first.Args[0]);       // D3DMetal keeps its cache per program name
        Assert.Equal("8", first.Args[2]);
        Assert.Equal(["0", "1", "2"], runner.HelperRuns.Select(c => c.Args[3]).ToArray());
        Assert.False(first.Env.ContainsKey("DYLD_INSERT_LIBRARIES"));                                     // the recorder must not run inside the helper
    }

    [Fact]
    public async Task A_finished_part_is_not_run_again_and_a_new_plan_starts_over()
    {
        var (s, runner, planDir) = await ReadyBottle(25000);
        await s.ReplayPlanAsync("warm-test", "Endfield.exe", 8);
        runner.HelperRuns.Clear();
        await s.ReplayPlanAsync("warm-test", "Endfield.exe", 8);
        Assert.Empty(runner.HelperRuns);

        // one part missing (an interrupted warm-up): only that part runs
        File.Delete(Directory.GetFiles(planDir, "shard-*-1.result").Single());
        await s.ReplayPlanAsync("warm-test", "Endfield.exe", 8);
        Assert.Equal(["1"], runner.HelperRuns.Select(c => c.Args[3]).ToArray());

        // a different plan (after a game update) replays everything and drops the old results
        runner.HelperRuns.Clear();
        File.AppendAllText(Path.Combine(planDir, WarmupPlanner.PlanFile), $"{99:x16}\t{99:x16}\t28,0,0,0,0,0,0,0,0\t-\t-\t0\n");
        await s.ReplayPlanAsync("warm-test", "Endfield.exe", 8);
        Assert.Equal(3, runner.HelperRuns.Count);
        Assert.Equal(3, Directory.GetFiles(planDir, "shard-*.result").Length);
    }

    [Fact]
    public async Task A_helper_that_leaves_no_result_is_reported_with_its_log()
    {
        FakeMingw();
        var s = Service(runner: new HelperRunner(Wine, writeResults: false));
        await s.CreateAsync("Warm test", "overwatch-battlenet");
        var planDir = Path.Combine(BottleService.WarmupDir(s.Get("warm-test")), "plan");
        Directory.CreateDirectory(planDir);
        File.WriteAllText(Path.Combine(planDir, WarmupPlanner.PlanFile), $"{1:x16}\t{1:x16}\t28,0,0,0,0,0,0,0,0\t-\t-\t0\n");
        var ex = await Assert.ThrowsAsync<BottleException>(() => s.ReplayPlanAsync("warm-test", "Endfield.exe", 4));
        Assert.Contains("warmup-0.log", ex.Message);
    }

    [Fact]
    public async Task Without_a_plan_it_says_so()
    {
        var s = Service();
        await s.CreateAsync("Warm test", "overwatch-battlenet");
        await Assert.ThrowsAsync<BottleException>(() => s.ReplayPlanAsync("warm-test", "Endfield.exe", 4));
    }

    [Fact]
    public void The_helper_source_ships_inside_gamey_and_paths_map_to_the_Z_drive()
    {
        Assert.Contains("D3D11CreateDevice", WarmupHelper.Source());
        Assert.Equal(@"Z:\Volumes\Game Drive\x", WarmupHelper.WindowsPath("/Volumes/Game Drive/x"));
        Assert.Equal("/Volumes/Game Drive/x", WarmupHelper.UnixPath(@"Z:\Volumes\Game Drive\x"));
    }
}
