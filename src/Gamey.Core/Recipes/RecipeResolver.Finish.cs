using Gamey.Core.Engines;
using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>The end of a resolve: the engine and its patches in order.</summary>
public sealed partial class RecipeResolver
{
    private void Finish(Ctx ctx, IncludeNode rootNode)
    {
        var res = ctx.Res;
        var present = res.Features.Select(f => f.Name).ToHashSet();
        foreach (var c in ctx.Conflicts.Where(c => present.Contains(c.B)))
            Report(ctx, rootNode, Severity.Error, $"The feature '{c.A}' can't be used together with '{c.B}'.", c.File, c.Line, $"Remove one of them from 'uses'.");

        if (ctx.PatchRequests.Count > 0)
        {
            // The recipe's patches keep its order; a bottle's own features are taken by name, so the order in which
            // they were switched on doesn't change the engine (same patches ⇒ same build).
            var requests = ctx.PatchRequests.Where(r => r.BottleFeature is null)
                .Concat(ctx.PatchRequests.Where(r => r.BottleFeature is not null).OrderBy(r => r.BottleFeature, StringComparer.Ordinal));
            var (ordered, problems) = PatchSeries.Order(requests.Select(r => new PatchRequest(r.Name, r.RequestedBy)), PatchesDir);
            foreach (var pr in problems)
            {
                var req = ctx.PatchRequests.FirstOrDefault(r => r.Name == pr.PatchName) ?? ctx.PatchRequests[0];
                Report(ctx, req.Node, Severity.Error, pr.Message, req.File, req.Line, pr.Hint);
            }
            res.Patches.AddRange(ordered);
            foreach (var p in ordered.Where(p => p.Def.Scope is not null))
            {
                if (FixScope.FromObject(p.Def.Scope, []) is not { } scope) continue;
                var by = System.Text.RegularExpressions.Regex.Match(p.RequestedBy, "^feature '(.+)'$") is { Success: true } m ? m.Groups[1].Value : p.RequestedBy;
                ctx.Scoped.Add(new ScopeUse($"patch {p.Name}", by, scope, p.Def.FilePath, 1));
            }
            foreach (var p in ordered)
            {
                var f = Path.GetFullPath(p.Def.FilePath);
                if (!res.Files.Contains(f)) res.Files.Add(f);
                foreach (var req in ctx.PatchRequests.Where(r => r.Name == p.Name))
                    req.Node.Note = $"for {p.Def.Target} ({p.Def.License})";
            }
        }

        var choice = ctx.EngineChoice is { } own && ctx.EngineSwaps.TryGetValue(own.Name, out var variant) ? variant : ctx.EngineChoice;
        var needsEngine = res.Patches.Count > 0 || ctx.NeededCaps.Count > 0;
        if (choice is null)
        {
            if (needsEngine && ctx.RootKind == KeyHints.Recipe)
            {
                var (file, line) = res.Patches.Count > 0 && ctx.PatchRequests.Count > 0
                    ? (ctx.PatchRequests[0].File, ctx.PatchRequests[0].Line) : (ctx.NeededCaps[0].File, ctx.NeededCaps[0].Line);
                Report(ctx, rootNode, Severity.Error, "These features need a specially built Wine, so the recipe must say which one.", file, line,
                    $"Add a line like:  engine: {Names(EnginesDir).FirstOrDefault() ?? "cx-wine-26.3"}   (available engines: {Join(Names(EnginesDir))})");
            }
            return;
        }

        var engineFile = Path.Combine(EnginesDir, choice.Value.Name + ".yml");
        var engineNode = new IncludeNode { Label = "engine: " + choice.Value.Name, File = engineFile };
        rootNode.Children.Add(engineNode);
        if (!File.Exists(engineFile))
        {
            var known = Names(EnginesDir);
            Report(ctx, engineNode, Severity.Error, $"There is no engine called '{choice.Value.Name}'.", choice.Value.File, choice.Value.Line,
                (KeyHints.Suggest(choice.Value.Name, known) is { } s ? $"Did you mean '{s}'? " : "") + $"Available engines: {Join(known)}");
            return;
        }

        EngineDefinition def;
        try { def = EngineDefinition.Load(engineFile); }
        catch (Exception ex)
        {
            Report(ctx, engineNode, Severity.Error, $"The engine file '{choice.Value.Name}' can't be read: {ex.Message}", engineFile, 1);
            return;
        }
        var fullEngine = Path.GetFullPath(engineFile);
        if (!res.Files.Contains(fullEngine)) res.Files.Add(fullEngine);

        var bad = false;
        foreach (var p in def.Validate())
        {
            Report(ctx, engineNode, p.IsError ? Severity.Error : Severity.Warning, $"Engine '{choice.Value.Name}': {p.Message}", engineFile, 1, p.Hint);
            bad |= p.IsError;
        }

        var provided = def.Provides.Concat(res.Patches.SelectMany(p => p.Def.Provides)).ToHashSet();
        foreach (var (cap, feature, file, line) in ctx.NeededCaps.Where(n => !provided.Contains(n.Cap)))
        {
            Report(ctx, engineNode, Severity.Error, $"The feature '{feature}' needs a Wine that can '{cap}', but the engine '{choice.Value.Name}' doesn't offer that.", file, line,
                provided.Count == 0 ? "Add a feature whose patch provides it, or choose another engine." : $"This engine offers: {string.Join(", ", provided.Order())}.");
            bad = true;
        }
        foreach (var p in res.Patches.Where(p => def.Base?.Id is not null && p.Def.Base != def.Base.Id))
        {
            var req = ctx.PatchRequests.FirstOrDefault(r => r.Name == p.Name);
            Report(ctx, engineNode, Severity.Error, $"The patch '{p.Name}' is made for '{p.Def.Base}', but the engine '{choice.Value.Name}' is based on '{def.Base!.Id}'.",
                req?.File ?? choice.Value.File, req?.Line ?? choice.Value.Line, "Use a patch for this Wine, or an engine with the matching base.");
            bad = true;
        }
        if (res.Diagnostics.Any(d => d.Severity == Severity.Error && ctx.PatchRequests.Any(r => r.Node.Problem == Severity.Error))) bad = true;

        res.Engine = choice.Value.Name;
        res.EngineDefinition = def;
        if (!bad)
        {
            res.EngineFingerprint = EngineFingerprint.Compute(def, res.Patches.Select(p => p.Def));
            engineNode.Note = $"build {EngineFingerprint.Short(res.EngineFingerprint)}";
        }

        Set(ctx, new EffectiveEntry("engine", [new SourcedValue(choice.Value.Name, choice.Value.File, choice.Value.Line)], false));
        if (res.EngineFingerprint is not null)
            Set(ctx, new EffectiveEntry("engine.build", [new SourcedValue(EngineFingerprint.Short(res.EngineFingerprint), engineFile, 1)], false));
        if (res.Patches.Count > 0)
            Set(ctx, new EffectiveEntry("engine.patches",
                res.Patches.Select(p =>
                {
                    var req = ctx.PatchRequests.FirstOrDefault(r => r.Name == p.Name);
                    return new SourcedValue(p.Name, req?.File ?? p.Def.FilePath, req?.Line ?? 1);
                }).ToList(), false));
    }
}
