using Gamey.Core.Bottles;
using Gamey.Core.Warmup;

/// <summary>gamey warmup …: build the shader warm-up plan from extracted assets and replay it in a bottle.</summary>
internal static class WarmupCommands
{
    /// <summary>Prints each new step of a warm-up on its own line.</summary>
    public static IProgress<WarmupProgress> ConsoleProgress()
    {
        var last = "";
        return new Progress<WarmupProgress>(p =>
        {
            var line = $"  shader warm-up – {p.Detail ?? p.Stage}" + (p.Total > 1 ? $" ({p.Done}/{p.Total})" : "");
            if (line != last) { Console.WriteLine(line); last = line; }
        });
    }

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
                AssetCatalog assets;
                if (Opt("--assets") is { } assetsDir)
                {
                    assets = new AssetCatalog();
                    Console.WriteLine($"Reading shaders from {assetsDir} …");
                    assets.Scan(assetsDir, ct);
                }
                else assets = AssetCatalog.Load(Path.Combine(dir, "assets"));
                var record = Path.Combine(dir, "record");
                var profile = ProfileStore.Load(record);
                var options = new PlanOptions { Tiers = (Opt("--tiers") ?? "learned,common").Split(','), LayoutsPerSignature = int.Parse(Opt("--layouts") ?? "1") };
                var plan = WarmupPlanner.Build(assets, profile, record, Path.Combine(dir, "plan"), options);
                Console.WriteLine($"{assets.Pairs.Count} shader pairs in the assets; learned from {profile.Files} recorded process(es), {profile.Keys.Count} pipelines.");
                Console.WriteLine($"Plan: {plan.Pipelines} pipelines ({plan.Learned} seen in play, {plan.Common} from the assets), {plan.Shaders} shaders ({plan.MissingShaders} missing).");
                Console.WriteLine($"Pairs left out: {plan.PairsWithoutStates} (no state learned for their pass), {plan.PairsWithoutLayout} (no vertex layout learned for their inputs).");
                return 0;
            }
            case "extract":
            {
                var extractor = ShaderExtractor.Locate() ?? throw new BottleException($"The shader extractor was not found. It ships inside Gamey.app; for a build from source set {ShaderExtractor.FolderEnv} to its folder.");
                var data = Opt("--data") ?? throw new BottleException("Give the game's data folder:  --data <…/StreamingAssets/VFS>");
                var game = Opt("--game") ?? throw new BottleException("Give the game name the extractor knows:  --game ArknightsEndfield");
                var named = (Opt("--blocks") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
                var store = new AssetStore(Path.Combine(dir, "assets"), Path.Combine(service.Home, "warmup", "scratch", bottle.Slug));
                foreach (var block in AssetStore.BlocksToRead(data, named))
                {
                    var stamp = AssetStore.StampOf(Path.Combine(data, block), extractor.Version);
                    if (store.IsCurrent(block, stamp)) { Console.WriteLine($"  {block}: already stored"); continue; }
                    var t = DateTime.UtcNow;
                    var pairs = await store.IngestAsync(extractor, data, block, game, stamp, ct);
                    Console.WriteLine($"  {block}: {pairs} shader pairs in {(DateTime.UtcNow - t).TotalSeconds:0} s");
                }
                return 0;
            }
            case "run":
            {
                var program = Opt("--program") ?? throw new BottleException("Give the game's program name:  --program Endfield.exe");
                var r = await service.ReplayPlanAsync(slug, program, int.Parse(Opt("--jobs") ?? "8"), ConsoleProgress(), ct);
                Console.WriteLine($"Compiled {r.Compiled} of {r.Pipelines} pipelines in {r.Seconds:0} s ({r.ShardsRun} of {r.Shards} parts run); shaders missing {r.Missing}, formats unsupported {r.FormatUnsupported}, failed {r.Failed}.");
                return r.Failed == 0 ? 0 : 2;
            }
            case "ensure":
            {
                var o = await service.EnsureShaderWarmupAsync(slug, ConsoleProgress(), ct);
                Console.WriteLine(o.Message);
                return o.Status is WarmupStatus.Ready or WarmupStatus.Prepared or WarmupStatus.NotConfigured or WarmupStatus.Off ? 0 : 1;
            }
            case "status":
            {
                var settings = bottle.Config.Settings;
                if (settings.ShaderWarmup is null) { Console.WriteLine("This game has no shader warm-up."); return 0; }
                var st = WarmupState.Load(Path.Combine(dir, "state.json"));
                var profile = ProfileStore.Load(Path.Combine(dir, "record"));
                var install = settings.GameProgram is { } gp ? GameInstall.Find(Path.Combine(bottle.Layout.Prefix, "drive_c"), gp, Path.Combine(dir, "install.txt")) : null;
                Console.WriteLine($"Game install:  {install ?? "not found"}");
                Console.WriteLine($"Shaders read:  {st.Blocks.Count} block(s) {(st.Blocks.Count == 0 ? "(not yet)" : "")}");
                Console.WriteLine($"Learned:       {profile.Keys.Count} pipelines from {profile.Files} recorded process(es)");
                Console.WriteLine($"Plan:          {st.PlanPipelines} pipelines{(string.IsNullOrEmpty(st.Note) ? "" : " – " + st.Note)}");
                Console.WriteLine($"Compiled:      {st.ReplayedPipelines} pipelines{(st.ReplayDone ? "" : " (a replay is still due)")}, {st.Failed} failed, {st.ReplaySeconds / 60:0.#} min last time{(st.LastRunUtc is null ? "" : ", " + st.LastRunUtc)}");
                Console.WriteLine($"Driver cache:  {st.CacheBytes / 1_000_000} MB when last compiled");
                return 0;
            }
            case "purge":
            {
                // Gamey's own warm-up data (read shaders, plan, state). What play taught (record/) stays unless --all.
                foreach (var d in new[] { "assets", "plan" }) if (Directory.Exists(Path.Combine(dir, d))) Directory.Delete(Path.Combine(dir, d), true);
                foreach (var f in new[] { "state.json", "replayed.tsv", "install.txt" }) if (File.Exists(Path.Combine(dir, f))) File.Delete(Path.Combine(dir, f));
                if (args.Contains("--all") && Directory.Exists(Path.Combine(dir, "record"))) Directory.Delete(Path.Combine(dir, "record"), true);
                Console.WriteLine(args.Contains("--all") ? "Removed the warm-up data, including what play taught." : "Removed the warm-up data; what play taught was kept (--all removes it too).");
                return 0;
            }
            default: throw new BottleException("gamey warmup ensure|status|purge|extract|plan|run <bottle>");
        }
    }
}
