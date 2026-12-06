namespace Gamey.Core.Warmup;

public sealed record PlanOptions
{
    /// <summary>"learned": exactly the pipelines seen in play. "common": every pair in the assets with the states and layouts learned for its pass and vertex inputs.</summary>
    public IReadOnlyList<string> Tiers { get; init; } = ["learned", "common"];
    /// <summary>How many vertex layouts a pair is tried with (the most used ones of its input signature).</summary>
    public int LayoutsPerSignature { get; init; } = 1;
}

public sealed record PlanStats(int Pipelines, int Learned, int Common, int Shaders, int MissingShaders, int PairsInAssets, int PairsWithoutStates, int PairsWithoutLayout);

/// <summary>Turns what the assets contain and what play has taught into the list the helper replays, plus the bytecode it needs.</summary>
public static class WarmupPlanner
{
    public const string PlanFile = "keys-plan.tsv";

    public static PlanStats Build(AssetCatalog assets, ProfileStore profile, string recordDir, string planDir, PlanOptions? options = null)
    {
        options ??= new PlanOptions();
        Directory.CreateDirectory(planDir);
        var lines = new List<PipelineKey>();
        var seen = new HashSet<PipelineKey>();
        int learned = 0, common = 0, noStates = 0, noLayout = 0;

        if (options.Tiers.Contains("learned"))
            foreach (var k in profile.Keys.OrderByDescending(x => x.Value).ThenBy(x => x.Key.Vs, StringComparer.Ordinal).ThenBy(x => x.Key.Ps, StringComparer.Ordinal))
                if (seen.Add(k.Key)) { lines.Add(k.Key); learned++; }

        if (options.Tiers.Contains("common"))
        {
            var states = profile.StatesByPass(assets.PassOf);
            var layouts = profile.LayoutsBySignature(assets.SignatureOf);
            foreach (var pair in assets.Pairs.OrderBy(p => p.Pass, StringComparer.Ordinal).ThenBy(p => p.Vs, StringComparer.Ordinal).ThenBy(p => p.Ps, StringComparer.Ordinal))
            {
                if (!states.TryGetValue(pair.Pass, out var st) || st.Count == 0) { noStates++; continue; }
                if (assets.SignatureOf(pair.Vs) is not { } sig || !layouts.TryGetValue(sig, out var ly) || ly.Count == 0) { noLayout++; continue; }
                foreach (var s in st)
                    foreach (var l in ly.Take(Math.Max(1, options.LayoutsPerSignature)))
                        if (seen.Add(new PipelineKey(pair.Vs, pair.Ps, s.Formats, s.Blend, l))) { lines.Add(new PipelineKey(pair.Vs, pair.Ps, s.Formats, s.Blend, l)); common++; }
            }
        }

        var shaders = lines.SelectMany(k => new[] { k.Vs, k.Ps }).ToHashSet(StringComparer.Ordinal);
        var missing = 0;
        foreach (var hash in shaders)
        {
            var target = Path.Combine(planDir, hash + ".dxbc");
            if (File.Exists(target)) continue;
            var source = assets.PathOf(hash);
            if (source is null || !File.Exists(source)) source = Path.Combine(recordDir, hash + ".dxbc");
            if (File.Exists(source)) File.Copy(source, target); else missing++;
        }

        var tmp = Path.Combine(planDir, PlanFile + ".tmp");
        File.WriteAllLines(tmp, lines.Select(k => k.ToLine()));
        File.Move(tmp, Path.Combine(planDir, PlanFile), overwrite: true);   // appears all at once: the helper never reads half a plan
        return new PlanStats(lines.Count, learned, common, shaders.Count, missing, assets.Pairs.Count, noStates, noLayout);
    }
}
