using Gamey.Core.Bottles;
using Gamey.Core.Warmup;
using Gamey.Core.Tests.Warmup;

namespace Gamey.Core.Tests.Bottles;

/// <summary>EnsureShaderWarmupAsync: the whole pre-step with a fake extractor, helper and system.</summary>
public class ShaderWarmupFlowTests : BottleTestBase
{
    private static readonly (string, uint, byte)[] Mesh = [("POSITION", 0, 7), ("TEXCOORD", 0, 3)];
    private readonly string _scratch = Directory.CreateTempSubdirectory("gamey-flow").FullName;
    private string _stamp = "macOS 1; Apple M1";
    private bool _running;
    private FakeHelperRunner _runner = null!;

    private string ExtractorCalls => Path.Combine(_scratch, "extractor-calls.txt");
    private int Extractions => File.Exists(ExtractorCalls) ? File.ReadAllLines(ExtractorCalls).Length : 0;
    private string CacheDir => Path.Combine(_scratch, "d3dm", "Game.exe");

    private static string Vs => Dxbc.HashText(TestDxbc.Vertex(Mesh));
    private static string Ps(byte salt) => Dxbc.HashText(TestDxbc.Pixel(salt));

    /// <summary>What the extractor leaves for a block: one shader with two programs sharing the vertex shader.</summary>
    private string ExtractorFolder()
    {
        var fixture = Path.Combine(_scratch, "fixture", "Lit.shader.bytecode");
        Directory.CreateDirectory(fixture);
        var n = 0;
        foreach (var (blob, ps) in new[] { (1, (byte)1), (2, (byte)2) })
            foreach (var code in new[] { TestDxbc.Vertex(Mesh), TestDxbc.Pixel(ps) })
            {
                var f = Path.Combine(fixture, $"{n++:0000}_endfield_dxbc_{n}.dxbc");
                File.WriteAllBytes(f, code);
                File.WriteAllText(f + ".metadata.json", $"{{\"SourceSubShaderIndex\":0,\"SourcePassIndex\":0,\"SourcePassName\":\"ForwardLit\",\"SourceProgramBlobIndex\":{blob},\"SourceSubProgramIndex\":0,\"SourceCompiledKeywords\":[],\"SourceLocalKeywords\":[]}}");
            }
        File.WriteAllText(Path.Combine(_scratch, "fixture", "Lit.shader"), "text");
        var dir = Path.Combine(_scratch, "extractor");
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, "AnimeStudio.CLI");
        File.WriteAllText(exe, $"#!/bin/sh\necho x >> \"{ExtractorCalls}\"\ncp -R \"{_scratch}/fixture/.\" \"$2\"\n");
        File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(dir, "libhostfxr.dylib"), "");
        return dir;
    }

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

    private async Task<(BottleService Service, string Install, string WarmDir)> GameBottle()
    {
        FakeMingw();
        _runner = new FakeHelperRunner(Wine, "Game.exe");
        var s = Service(runner: _runner);
        var recipe = File.ReadAllText(Path.Combine(Recipes, "overwatch-battlenet.yml"))
            + "\ngame_program: Game.exe\nshader_warmup:\n  game: G\n  data: Data/VFS\n  blocks:\n    - B1\n  version:\n    - Data/VFS/*/*.blc\n    - config.ini\n  jobs: 4\n";
        WriteRecipe("warm-game", recipe);
        await s.CreateAsync("Warm game", "warm-game");
        var bottle = s.Get("warm-game");
        var install = Path.Combine(bottle.Layout.Prefix, "drive_c", "Games", "Game");
        Directory.CreateDirectory(Path.Combine(install, "Data", "VFS", "B1"));
        File.WriteAllText(Path.Combine(install, "Game.exe"), "exe");
        File.WriteAllText(Path.Combine(install, "config.ini"), "version=1");
        File.WriteAllText(Path.Combine(install, "Data", "VFS", "B1", "B1.blc"), "index 1");
        s.WarmupSystemStamp = _ => Task.FromResult(_stamp);
        s.WarmupCacheDir = (_, _) => Task.FromResult<string?>(CacheDir);
        s.WarmupGameRunning = (_, _) => Task.FromResult(_running);
        s.WarmupExtractor = () => ShaderExtractor.Locate(k => k == ShaderExtractor.FolderEnv ? ExtractorFolder() : null);
        return (s, install, BottleService.WarmupDir(bottle));
    }

    private static void Learn(string warmDir, string file, params string[] lines)
    {
        var rec = Path.Combine(warmDir, "record"); Directory.CreateDirectory(rec);
        File.WriteAllLines(Path.Combine(rec, file), lines);
    }

    private static string Key(string ps, string formats, string layout = "POSITION:0:6:0:0:0:0") => string.Join('\t', Vs, ps, formats, "-", layout, "1.0");

    private void GrowCache(int bytes = 1000)
    {
        Directory.CreateDirectory(CacheDir);
        File.WriteAllBytes(Path.Combine(CacheDir, "shaders.cache"), new byte[bytes]);   // what D3DMetal leaves behind after the helper ran
    }

    private string DeltaFile(string warmDir) => Path.Combine(warmDir, "plan", WarmupPlanner.PlanFile);

    [Fact]
    public async Task First_start_reads_the_shaders_plans_and_compiles_then_the_next_start_costs_nothing()
    {
        var (s, _, warm) = await GameBottle();
        Learn(warm, "keys-1.tsv", Key(Ps(1), "28,0,0,0,0,0,0,0,0"));
        var steps = new List<string>();
        var first = await s.EnsureShaderWarmupAsync("warm-game", new Progress<WarmupProgress>(p => steps.Add(p.Stage)));
        GrowCache();

        Assert.Equal(WarmupStatus.Prepared, first.Status);
        Assert.Equal(1, Extractions);
        Assert.Contains("extract", steps); Assert.Contains("plan", steps); Assert.Contains("compile", steps);
        Assert.Equal(2, first.Replay!.Pipelines);                                       // the played pair, and the second pair spread from it
        Assert.Equal(["Game.exe"], _runner.HelperRuns.Select(c => Path.GetFileName(c.Args[0])).Distinct().ToArray());
        Assert.Equal("4", _runner.HelperRuns[0].Args[2]);                               // jobs from the recipe

        _runner.HelperRuns.Clear();
        var again = await s.EnsureShaderWarmupAsync("warm-game");
        Assert.Equal(WarmupStatus.Ready, again.Status);
        Assert.Equal(1, Extractions);                                                   // the block is stamped: not read again
        Assert.Empty(_runner.HelperRuns);
    }

    [Fact]
    public async Task Playing_more_only_costs_what_was_learned()
    {
        var (s, _, warm) = await GameBottle();
        Learn(warm, "keys-1.tsv", Key(Ps(1), "28,0,0,0,0,0,0,0,0"));
        await s.EnsureShaderWarmupAsync("warm-game"); GrowCache();
        _runner.HelperRuns.Clear();

        Learn(warm, "keys-2.tsv", Key(Ps(2), "10,0,0,0,0,0,0,0,40"));               // a new state seen in the next session
        var o = await s.EnsureShaderWarmupAsync("warm-game");
        Assert.Equal(WarmupStatus.Prepared, o.Status);
        Assert.Equal(1, Extractions);
        Assert.True(o.Replay!.Pipelines < File.ReadLines(Path.Combine(warm, "plan", WarmupPlanner.FullFile)).Count());   // not everything again
        Assert.All(File.ReadLines(DeltaFile(warm)), l => Assert.Contains("10,0,0,0,0,0,0,0,40", l));
    }

    [Fact]
    public async Task A_game_update_reads_the_shaders_again_and_a_played_game_alone_does_not()
    {
        var (s, install, warm) = await GameBottle();
        Learn(warm, "keys-1.tsv", Key(Ps(1), "28,0,0,0,0,0,0,0,0"));
        await s.EnsureShaderWarmupAsync("warm-game"); GrowCache();
        File.WriteAllText(Path.Combine(install, "Data", "VFS", "B1", "x.chk"), new string('x', 5000));         // data changed, index same
        await s.EnsureShaderWarmupAsync("warm-game");
        Assert.Equal(1, Extractions);

        File.WriteAllText(Path.Combine(install, "Data", "VFS", "B1", "B1.blc"), "index 2");                     // the game updated
        await s.EnsureShaderWarmupAsync("warm-game");
        Assert.Equal(2, Extractions);
    }

    [Fact]
    public async Task A_cleaned_driver_cache_or_a_new_system_replays_everything()
    {
        var (s, _, warm) = await GameBottle();
        Learn(warm, "keys-1.tsv", Key(Ps(1), "28,0,0,0,0,0,0,0,0"));
        await s.EnsureShaderWarmupAsync("warm-game"); GrowCache();
        _runner.HelperRuns.Clear();

        Directory.Delete(CacheDir, true);                                               // macOS cleaned its caches
        var cleaned = await s.EnsureShaderWarmupAsync("warm-game");
        Assert.Equal(WarmupStatus.Prepared, cleaned.Status);
        Assert.Equal(2, cleaned.Replay!.Pipelines);
        GrowCache();

        _stamp = "macOS 2; Apple M1";                                                  // a system update
        var updated = await s.EnsureShaderWarmupAsync("warm-game");
        Assert.Equal(WarmupStatus.Prepared, updated.Status);
        Assert.Equal(2, updated.Replay!.Pipelines);
    }

    [Fact]
    public async Task Nothing_is_compiled_while_the_game_runs_or_before_it_is_installed_or_without_an_extractor()
    {
        var (s, install, warm) = await GameBottle();
        Learn(warm, "keys-1.tsv", Key(Ps(1), "28,0,0,0,0,0,0,0,0"));
        _running = true;
        Assert.Equal(WarmupStatus.GameRunning, (await s.EnsureShaderWarmupAsync("warm-game")).Status);
        _running = false;
        s.WarmupExtractor = () => null;
        var o = await s.EnsureShaderWarmupAsync("warm-game");
        Assert.Equal(WarmupStatus.Unavailable, o.Status);
        Assert.Contains("extractor", o.Message);
        Assert.Empty(_runner.HelperRuns);

        File.Delete(Path.Combine(install, "Game.exe")); File.Delete(Path.Combine(warm, "install.txt"));
        Assert.Equal(WarmupStatus.NotInstalled, (await s.EnsureShaderWarmupAsync("warm-game")).Status);
    }

    [Fact]
    public async Task A_game_without_anything_learned_yet_is_ready_and_says_to_play_once()
    {
        var (s, _, _) = await GameBottle();
        var o = await s.EnsureShaderWarmupAsync("warm-game");
        Assert.Equal(WarmupStatus.Ready, o.Status);
        Assert.Contains("play the game once", o.Message);
        Assert.Empty(_runner.HelperRuns);
    }

    [Fact]
    public async Task Starting_the_launcher_prepares_the_shaders_first_unless_asked_not_to()
    {
        var (s, _, warm) = await GameBottle();
        Learn(warm, "keys-1.tsv", Key(Ps(1), "28,0,0,0,0,0,0,0,0"));
        var skipped = await s.StartAsync("warm-game", options: new RunOptions { SkipWarmup = true });
        Assert.Empty(_runner.HelperRuns);
        Assert.Null(skipped.Note);

        // a program other than the recipe's own entry is not preceded by a warm-up
        await s.StartAsync("warm-game", "probe.exe");
        Assert.Empty(_runner.HelperRuns);

        var r = await s.StartAsync("warm-game");
        Assert.NotEmpty(_runner.HelperRuns);
        Assert.Contains("Prepared 2 pipelines", r.Note);
        Assert.Contains("shader warm-up", File.ReadAllText(r.LogFile));
        Assert.Equal(4242, r.Pid);                                                      // and the launcher still started
    }

    [Fact]
    public async Task An_ordinary_recipe_is_not_touched_by_any_of_this()
    {
        FakeMingw();
        var s = Service();
        await s.CreateAsync("Plain", "overwatch-battlenet");
        Assert.Equal(WarmupStatus.NotConfigured, (await s.EnsureShaderWarmupAsync("plain")).Status);
        var r = await s.StartAsync("plain", "probe.exe");
        Assert.Null(r.Note);
    }
}
