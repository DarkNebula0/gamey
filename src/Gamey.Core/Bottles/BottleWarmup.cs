using System.Security.Cryptography;
using Gamey.Core.Warmup;

namespace Gamey.Core.Bottles;

/// <summary>One step of a warm-up. <see cref="Fraction"/> maps the steps onto one bar: reading the game's shaders, planning, then compiling.</summary>
public sealed record WarmupProgress(string Stage, int Done, int Total, string? Detail = null)
{
    public double Fraction => Stage switch
    {
        "check" => 0,
        "extract" => 0.30 * Part,
        "plan" => 0.30,
        "helper" => 0.32,
        "compile" => 0.35 + 0.65 * Part,
        _ => 1,
    };

    private double Part => Total <= 0 ? 0 : Math.Clamp((double)Done / Total, 0, 1);

    /// <summary>The quick check at the start of every start is not worth a panel; reading, planning and compiling are.</summary>
    public bool IsWork => Stage is "extract" or "plan" or "helper" or "compile";
}

public sealed record ReplaySummary(int Pipelines, int Shards, int ShardsRun, int Compiled, int Missing, int FormatUnsupported, int Failed, double Seconds);

public sealed partial class BottleService
{
    public const int PipelinesPerShard = 10000;

    /// <summary>The folder where a bottle keeps its warm-up: what was recorded, the plan, and the state.</summary>
    public static string WarmupDir(Bottle bottle) => Path.Combine(bottle.Layout.Root, "warmup");

    /// <summary>
    /// Replays the plan in &lt;bottle&gt;/warmup/plan with the helper: one process at a time (the driver caches are written per
    /// process when it ends), named like the game, because D3DMetal keeps its pipeline cache per program name. The plan is cut
    /// into shards; a shard that finished for this exact plan is not run again, so an interrupted warm-up resumes.
    /// </summary>
    public async Task<ReplaySummary> ReplayPlanAsync(string slug, string gameProgram, int jobs, IProgress<WarmupProgress>? progress = null, CancellationToken ct = default)
    {
        var bottle = Get(slug);
        var planDir = Path.Combine(WarmupDir(bottle), "plan");
        var planFile = Path.Combine(planDir, WarmupPlanner.PlanFile);
        if (!File.Exists(planFile)) throw new BottleException($"'{bottle.Config.Name}' has no warm-up plan yet.");
        var pipelines = File.ReadLines(planFile).Count();
        var tag = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(planFile)))[..10].ToLowerInvariant();
        var shards = Math.Max(1, (pipelines + PipelinesPerShard - 1) / PipelinesPerShard);
        foreach (var old in Directory.GetFiles(planDir, "shard-*.result").Where(f => !Path.GetFileName(f).StartsWith($"shard-{tag}-", StringComparison.Ordinal))) File.Delete(old);

        progress?.Report(new WarmupProgress("helper", 0, shards, "building the helper"));
        var built = await WarmupHelper.EnsureBuiltAsync(Home, ct).ConfigureAwait(false);
        var runDir = Path.Combine(Home, "warmup", "run", bottle.Slug);
        Directory.CreateDirectory(runDir);
        var exe = Path.Combine(runDir, gameProgram);
        if (!File.Exists(exe) || new FileInfo(exe).Length != new FileInfo(built).Length || File.GetLastWriteTimeUtc(exe) < File.GetLastWriteTimeUtc(built)) File.Copy(built, exe, overwrite: true);

        int compiled = 0, missing = 0, unsupported = 0, failed = 0, ran = 0; double seconds = 0;
        for (var i = 0; i < shards; i++)
        {
            ct.ThrowIfCancellationRequested();
            var result = Path.Combine(planDir, $"shard-{tag}-{i}.result");
            if (ShardResult.Read(result) is null)
            {
                progress?.Report(new WarmupProgress("compile", i, shards, $"part {i + 1} of {shards}"));
                var args = new List<string> { WarmupHelper.WindowsPath(planDir), Math.Clamp(jobs, 1, 16).ToString(), i.ToString(), shards.ToString(), "1800", WarmupHelper.WindowsPath(result) };
                await RunAsync(slug, exe, args, new RunOptions { Timeout = TimeSpan.FromMinutes(40), LogName = $"warmup-{i}", RemoveEnvironment = ["DYLD_INSERT_LIBRARIES"] }, ct).ConfigureAwait(false);
                if (ShardResult.Read(result) is null) throw new BottleException($"The warm-up helper did not finish part {i + 1} of {shards}. See {Path.Combine(bottle.Layout.Logs, $"warmup-{i}.log")}");
                ran++;
            }
            var r = ShardResult.Read(result)!;
            compiled += r.Compiled; missing += r.Missing; unsupported += r.FormatUnsupported; failed += r.Failed; seconds += r.Seconds;
        }
        progress?.Report(new WarmupProgress("compile", shards, shards, "done"));
        return new ReplaySummary(pipelines, shards, ran, compiled, missing, unsupported, failed, seconds);
    }
}

public enum WarmupStatus { NotConfigured, Off, NotInstalled, Unavailable, GameRunning, Ready, Prepared }

/// <summary>What a warm-up check did, in words a player can read. Never an error: the game starts either way.</summary>
public sealed record WarmupOutcome(WarmupStatus Status, string Message, ReplaySummary? Replay = null);

public sealed partial class BottleService
{
    public const int WarmupPlannerFormat = 1;

    /// <summary>The driver, macOS build and GPU a replay was made for; a different one makes the cache stale. Replaceable for tests.</summary>
    public Func<CancellationToken, Task<string>> WarmupSystemStamp { get; set; } = DefaultSystemStamp;
    /// <summary>The folder where D3DMetal keeps its pipeline cache for a program (null when unknown).</summary>
    public Func<string, CancellationToken, Task<string?>> WarmupCacheDir { get; set; } = DefaultCacheDir;
    /// <summary>Whether the game is running now (the helper must not run then: the game would overwrite its cache when it ends).</summary>
    public Func<string, CancellationToken, Task<bool>> WarmupGameRunning { get; set; } = DefaultGameRunning;
    /// <summary>Finds the shader extractor; replaceable for tests.</summary>
    public Func<ShaderExtractor?> WarmupExtractor { get; set; } = () => ShaderExtractor.Locate();

    private static async Task<string> DefaultSystemStamp(CancellationToken ct)
    {
        var os = await Util.Proc.RunAsync("/usr/bin/sw_vers", ["-buildVersion"], ct: ct).ConfigureAwait(false);
        var cpu = await Util.Proc.RunAsync("/usr/sbin/sysctl", ["-n", "machdep.cpu.brand_string"], ct: ct).ConfigureAwait(false);
        return $"macOS {os.Stdout.Trim()}; {cpu.Stdout.Trim()}";
    }

    private static async Task<string?> DefaultCacheDir(string program, CancellationToken ct)
    {
        var r = await Util.Proc.RunAsync("/usr/bin/getconf", ["DARWIN_USER_CACHE_DIR"], ct: ct).ConfigureAwait(false);
        return r.ExitCode == 0 && r.Stdout.Trim() is { Length: > 0 } root ? Path.Combine(root, "d3dm", program) : null;
    }

    private static async Task<bool> DefaultGameRunning(string program, CancellationToken ct)
    {
        // pid and command; Gamey's own line is skipped (its arguments can name the game, e.g. --env for one run)
        var r = await Util.Proc.RunAsync("/bin/ps", ["-Ao", "pid=,command="], ct: ct).ConfigureAwait(false);
        var self = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return r.Stdout.Split('\n').Select(l => l.TrimStart()).Any(l => !l.StartsWith(self + " ", StringComparison.Ordinal) &&
            l.Contains(program, StringComparison.OrdinalIgnoreCase) && !l.Contains("/warmup/run/", StringComparison.Ordinal) && !l.Contains("warmup ", StringComparison.Ordinal));
    }

    private static long DirectoryBytes(string? dir) => dir is not null && Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;

    /// <summary>
    /// Makes sure the game's shaders are prepared: reads them out of the game's data when the game's version changed, makes the
    /// plan (what the assets contain, shaped by what play has taught), and has the helper compile what the driver doesn't have.
    /// Fast when nothing changed. Failures to prepare are reported as an outcome, never thrown: the game must start anyway.
    /// </summary>
    public async Task<WarmupOutcome> EnsureShaderWarmupAsync(string slug, IProgress<WarmupProgress>? progress = null, CancellationToken ct = default)
    {
        var bottle = Get(slug);
        var settings = bottle.Config.Settings;
        if (settings.ShaderWarmup is not { } spec || settings.GameProgram is not { } program) return new(WarmupStatus.NotConfigured, "This game has no shader warm-up.");
        if (string.Equals(Environment.GetEnvironmentVariable("GAMEY_WARMUP"), "off", StringComparison.OrdinalIgnoreCase)) return new(WarmupStatus.Off, "Shader warm-up is switched off (GAMEY_WARMUP=off).");

        var dir = WarmupDir(bottle);
        var statePath = Path.Combine(dir, "state.json");
        var state = WarmupState.Load(statePath);
        var install = GameInstall.Find(Path.Combine(bottle.Layout.Prefix, "drive_c"), program, Path.Combine(dir, "install.txt"));
        if (install is null) return new(WarmupStatus.NotInstalled, $"{program} isn't installed in this bottle yet. Shaders are prepared the first time it is started after installing.");
        if (await WarmupGameRunning(program, ct).ConfigureAwait(false)) return new(WarmupStatus.GameRunning, "The game is running; its shaders are prepared the next time it is started.");

        try
        {
            // The 'common' tier reads the game's shader assets (Unity games, through the extractor); 'learned' only replays what
            // play recorded, so it needs nothing from the game's files and works for any DirectX 11 game.
            var readsAssets = spec.Tiers.Contains("common");
            progress?.Report(new WarmupProgress("check", 0, 1, "checking the game's version"));
            var fingerprint = GameInstall.VersionFingerprint(install, spec.Version, out var versionFiles);
            if (readsAssets && versionFiles == 0) return new(WarmupStatus.Unavailable, "None of the files that tell the game's version were found, so its shaders can't be prepared.");

            // 1. the game's shaders, once per version of each block
            var extractor = readsAssets ? WarmupExtractor() : null;
            var dataDir = Path.Combine(install, spec.Data);
            var blocks = readsAssets ? AssetStore.BlocksToRead(dataDir, spec.Blocks) : [];
            var assetsDir = Path.Combine(dir, "assets");
            var store = new AssetStore(assetsDir, Path.Combine(Home, "warmup", "scratch", bottle.Slug));
            var stamps = new Dictionary<string, string>();
            var extractorNote = "";
            for (var i = 0; i < blocks.Count; i++)
            {
                var block = blocks[i];
                var stamp = AssetStore.StampOf(Path.Combine(dataDir, block), extractor?.Version ?? "none");
                if (store.IsCurrent(block, stamp)) { stamps[block] = stamp; continue; }
                if (extractor is null)
                {
                    if (File.Exists(Path.Combine(store.BlockDir(block), AssetCatalog.CatalogFile))) { stamps[block] = File.ReadAllText(Path.Combine(store.BlockDir(block), "stamp")).Trim(); extractorNote = " (the shader extractor wasn't found, using the shaders read earlier)"; }
                    continue;
                }
                progress?.Report(new WarmupProgress("extract", i, blocks.Count, $"reading the game's shaders ({block}); once per game version"));
                try { await store.IngestAsync(extractor, dataDir, block, spec.Game, stamp, ct).ConfigureAwait(false); stamps[block] = stamp; }
                catch (BottleException ex) { extractorNote = $" (reading {block} failed: {ex.Message.Split('\n')[0]})"; }
            }
            if (readsAssets) store.Forget(blocks);
            if (readsAssets && stamps.Count == 0) return new(WarmupStatus.Unavailable, extractor is null ? $"The shader extractor wasn't found, so this game's shaders can't be prepared. It ships inside Gamey.app (for a build from source set {ShaderExtractor.FolderEnv})." : "The game's shaders couldn't be read" + extractorNote + ".");

            // 2. the plan, made again only when the assets or what play taught changed
            var record = Path.Combine(dir, "record");
            var planDir = Path.Combine(dir, "plan");
            var replayedFile = Path.Combine(dir, "replayed.tsv");
            var profile = ProfileStore.Load(record);
            var inputs = Hash(string.Join('\n', stamps.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Key + "=" + s.Value)), profile.Digest(), string.Join(',', spec.Tiers), WarmupPlannerFormat.ToString());
            if (state.PlanInputs != inputs || !File.Exists(Path.Combine(planDir, WarmupPlanner.FullFile)))
            {
                progress?.Report(new WarmupProgress("plan", 0, 1, "working out what the game can draw"));
                var plan = WarmupPlanner.Build(AssetCatalog.Load(assetsDir), profile, record, planDir, new PlanOptions { Tiers = spec.Tiers });
                var (all, todo) = WarmupPlanner.SplitDelta(planDir, replayedFile);
                state.PlanInputs = inputs; state.PlanPipelines = all; state.ReplayDone = todo == 0; state.Blocks = stamps;
                state.Note = $"{plan.Pipelines} pipelines from {plan.PairsInAssets} shader pairs";
                state.Save(statePath);
            }

            // 3. is the driver's cache still the one the plan was replayed into?
            var system = Hash(await WarmupSystemStamp(ct).ConfigureAwait(false), settings.EngineFingerprint ?? "", string.Join(',', settings.Runtimes.Select(r => r.Name + " " + r.Version)));
            var cacheDir = await WarmupCacheDir(program, ct).ConfigureAwait(false);
            var cacheBytes = DirectoryBytes(cacheDir);
            if (state.ReplayedPipelines > 0 && (state.SystemStamp != system || cacheBytes == 0 || cacheBytes < state.CacheBytes * 6 / 10))
            {
                WarmupPlanner.ResetDelta(planDir, replayedFile);
                state.ReplayDone = false;
                state.Note = state.SystemStamp != system ? "the driver or system changed" : "the driver's cache was cleaned";
                progress?.Report(new WarmupProgress("check", 0, 1, state.Note));
            }

            if (state.ReplayDone)
            {
                state.GameFingerprint = fingerprint; state.Save(statePath);
                return new(WarmupStatus.Ready, state.PlanPipelines == 0 ? "Nothing to prepare yet: play the game once so Gamey learns how it draws." + extractorNote : $"Shaders are prepared ({state.ReplayedPipelines} pipelines).{extractorNote}");
            }

            // 4. compile what the driver doesn't have yet
            if (!File.Exists(Path.Combine(planDir, WarmupPlanner.PlanFile)) || new FileInfo(Path.Combine(planDir, WarmupPlanner.PlanFile)).Length == 0)
            {
                state.ReplayDone = true; state.Save(statePath);
                return new(WarmupStatus.Ready, "Nothing to prepare yet: play the game once so Gamey learns how it draws." + extractorNote);
            }
            var summary = await ReplayPlanAsync(slug, program, spec.Jobs, progress, ct).ConfigureAwait(false);
            WarmupPlanner.MarkReplayed(planDir, replayedFile);
            state.ReplayDone = true; state.SystemStamp = system; state.GameFingerprint = fingerprint;
            state.ReplayedPipelines = File.ReadLines(replayedFile).Count(); state.Failed = summary.Failed; state.ReplaySeconds = summary.Seconds;
            state.CacheBytes = DirectoryBytes(cacheDir); state.LastRunUtc = DateTime.UtcNow.ToString("o");
            state.Save(statePath);
            return new(WarmupStatus.Prepared, $"Prepared {summary.Compiled} pipelines in {summary.Seconds / 60:0.#} min." + extractorNote, summary);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is BottleException or IOException or UnauthorizedAccessException)
        {
            return new(WarmupStatus.Unavailable, "Shaders couldn't be prepared this time: " + ex.Message.Split('\n')[0]);
        }
    }

    private static string Hash(params string[] parts) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\u001f', parts)))).ToLowerInvariant();
}
