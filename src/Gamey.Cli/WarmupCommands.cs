using Gamey.Core.Bottles;
using Gamey.Core.Warmup;

/// <summary>gamey warmup …: build the shader warm-up plan from extracted assets and replay it in a bottle.</summary>
internal static class WarmupCommands
{
    public static async Task<int> Run(string[] args, string recipesRoot, Func<string> home, CancellationToken ct)
    {
        string? Opt(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var verb = args[1];
        var slug = args.Length > 2 && !args[2].StartsWith("--") ? args[2] : throw new BottleException("Name the bottle:  gamey warmup " + verb + " <bottle>");
        var service = new BottleService(home(), recipesRoot, new Gamey.Core.Bottles.ProcessWineRunner());
        var bottle = service.Get(slug);
        var dir = BottleService.WarmupDir(bottle);
        switch (verb)
        {
            case "plan":
            {
                var assetsDir = Opt("--assets") ?? throw new BottleException("Give the folder the extractor wrote:  --assets <folder>");
                var assets = new AssetCatalog();
                Console.WriteLine($"Reading shaders from {assetsDir} …");
                assets.Scan(assetsDir, ct);
                var record = Path.Combine(dir, "record");
                var profile = ProfileStore.Load(record);
                var options = new PlanOptions { Tiers = (Opt("--tiers") ?? "learned,common").Split(','), LayoutsPerSignature = int.Parse(Opt("--layouts") ?? "1") };
                var plan = WarmupPlanner.Build(assets, profile, record, Path.Combine(dir, "plan"), options);
                Console.WriteLine($"{assets.Pairs.Count} shader pairs in the assets; learned from {profile.Files} recorded process(es), {profile.Keys.Count} pipelines.");
                Console.WriteLine($"Plan: {plan.Pipelines} pipelines ({plan.Learned} seen in play, {plan.Common} from the assets), {plan.Shaders} shaders ({plan.MissingShaders} missing).");
                Console.WriteLine($"Pairs left out: {plan.PairsWithoutStates} (no state learned for their pass), {plan.PairsWithoutLayout} (no vertex layout learned for their inputs).");
                return 0;
            }
            case "run":
            {
                var program = Opt("--program") ?? throw new BottleException("Give the game's program name:  --program Endfield.exe");
                var last = "";
                var progress = new Progress<WarmupProgress>(p =>
                {
                    var line = $"  {p.Stage}: {p.Detail ?? ""} ({p.Done}/{p.Total})";
                    if (line != last) { Console.WriteLine(line); last = line; }
                });
                var r = await service.ReplayPlanAsync(slug, program, int.Parse(Opt("--jobs") ?? "8"), progress, ct);
                Console.WriteLine($"Compiled {r.Compiled} of {r.Pipelines} pipelines in {r.Seconds:0} s ({r.ShardsRun} of {r.Shards} parts run); shaders missing {r.Missing}, formats unsupported {r.FormatUnsupported}, failed {r.Failed}.");
                return r.Failed == 0 ? 0 : 2;
            }
            default: throw new BottleException("gamey warmup plan|run <bottle>");
        }
    }
}
