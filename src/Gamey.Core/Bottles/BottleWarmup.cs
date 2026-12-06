using System.Security.Cryptography;
using Gamey.Core.Warmup;

namespace Gamey.Core.Bottles;

public sealed record WarmupProgress(string Stage, int Done, int Total, string? Detail = null);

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
