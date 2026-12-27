using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Games;
using Gamey.Core.Recipes;
using System.Text.Json.Nodes;

namespace Gamey.Cli.Commands;

/// <summary>Patches of an engine: checking, editing, exporting.</summary>
internal static class PatchCommands
{
    public static (EngineDefinition Engine, IReadOnlyList<ResolvedPatch> Series, string Recipe) FromRecipe(CliContext c, string recipe)
    {
        var r = new RecipeResolver(c.Recipes).ResolveSetup(recipe) ?? throw new BottleException($"There is no recipe called '{recipe}'.");
        if (r.HasErrors)
            throw new BottleException($"Recipe '{recipe}' has problems:\n" + string.Join("\n", r.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => $"  • {Path.GetFileName(d.File)}:{d.Line}  {d.Message}")));
        if (r.EngineDefinition is null) throw new BottleException($"Recipe '{recipe}' doesn't use an engine, so it has no patches.");
        return (r.EngineDefinition, r.Patches, recipe);
    }

    /// <summary>The patch the arguments name, and its file.</summary>
    private static (string Name, string File) Named(CliContext c, string example)
    {
        var name = c.PosOrNull(2) ?? throw new BottleException($"Which patch? e.g.  {example}");
        var file = Path.Combine(c.Recipes, "patches", name + ".yml");
        return File.Exists(file) ? (name, file) : throw new BottleException($"There is no patch called '{name}'.");
    }

    public static async Task<int> Run(CliContext c, string verb)
    {
        switch (verb)
        {
            case "check":
            {
                var (engine, series, recipe) = FromRecipe(c, c.Opt("--recipe"));
                var tools = new PatchTools(c.Home());
                Console.WriteLine($"Engine {engine.Id}: base {engine.Base!.Id}, {series.Count} patch(es) for recipe '{recipe}'");
                var (archive, sha) = await tools.FetchBaseAsync(engine, Terminal.Download);
                Console.Error.WriteLine();
                if (string.IsNullOrWhiteSpace(engine.Base.Sha256)) Console.WriteLine($"  (source not pinned yet – its sha256 is {sha})");
                var results = await tools.CheckAsync(engine, series, archive);
                foreach (var r in results)
                {
                    Console.WriteLine($"{(r.Status == PatchStatus.Ok ? "✔" : r.Status == PatchStatus.Failed ? "✖" : "–")} {r.Patch,-28} {r.RequestedBy}");
                    if (r.Status != PatchStatus.Ok && r.Error is not null) Console.WriteLine("    " + r.Error.Replace("\n", "\n    "));
                }
                var ok = results.All(r => r.Status == PatchStatus.Ok);
                Console.WriteLine(ok ? "All patches apply cleanly, in order." : "Some patches don't apply – the engine can't be built with this recipe yet.");
                return ok ? 0 : 1;
            }
            case "workspace":
            {
                var (engine, series, _) = FromRecipe(c, c.Opt("--recipe"));
                var tools = new PatchTools(c.Home());
                var (archive, _) = await tools.FetchBaseAsync(engine, Terminal.Download);
                Console.Error.WriteLine();
                var dir = Path.GetFullPath(c.Opt("--out"));
                await tools.CreateWorkspaceAsync(engine, series, archive, dir);
                Console.WriteLine($"Workspace ready: {dir}\nOne git commit per patch (message '[patch: name]'). Edit, then amend that commit, then:\n  gamey patch export <patch> --workspace {dir}");
                return 0;
            }
            case "edit":
            {
                // gamey patch edit <patch> [--json]: a git workspace with the base source, the patches it comes after, and this patch as the last commit
                var (name, file) = Named(c, "gamey patch edit wine-mouselook");
                var def = PatchDefinition.Load(file);
                var engine = Directory.EnumerateFiles(Path.Combine(c.Recipes, "engines"), "*.yml").Select(EngineDefinition.Load)
                    .FirstOrDefault(e => e.Base?.Id == def.Base) ?? throw new BottleException($"No engine in recipes/engines builds from '{def.Base}', the base this patch is for.");
                var (series, problems) = PatchSeries.Order([new PatchRequest(name, "gamey patch edit")], Path.Combine(c.Recipes, "patches"));
                if (problems.Count > 0) throw new BottleException(string.Join("\n", problems.Select(x => x.Message)));
                var ws = await new PatchTools(c.Home()).EditWorkspaceAsync(engine, series, m => Console.Error.WriteLine(m));
                if (c.Has("--json"))
                {
                    Console.WriteLine(StatusJson.Write(new JsonObject
                    {
                        ["workspace"] = ws.Dir, ["patch"] = ws.Patch, ["reused"] = ws.Reused, ["yaml"] = file,
                        ["files"] = new JsonArray(ws.Files.Select(f => (JsonNode?)f).ToArray()),
                    }));
                    return 0;
                }
                Console.WriteLine($"Workspace: {ws.Dir}{(ws.Reused ? "  (reused)" : "")}");
                foreach (var f in ws.Files) Console.WriteLine("  " + f);
                Console.WriteLine($"Edit those files, then:  gamey patch save {name}");
                return 0;
            }
            case "save":
            {
                // gamey patch save <patch>: the edits in its edit workspace become the patch again (diff and sha256 in its YAML)
                var (name, file) = Named(c, "gamey patch save wine-mouselook");
                var tools = new PatchTools(c.Home());
                var dir = Path.Combine(tools.WorkDir, "patch-edit", name);
                if (!Directory.Exists(dir)) throw new BottleException($"There is no edit workspace for '{name}'. Open one with:  gamey patch edit {name}");
                if (await tools.SaveEditAsync(dir, PatchDefinition.Load(file)) is not { } saved) { Console.WriteLine($"Nothing changed in the source, so {name} stays as it is."); return 0; }
                Console.WriteLine($"Saved {Path.GetFileName(saved.File)}: new sha256 {saved.Sha256}");
                return 0;
            }
            case "export":
            {
                var (name, file) = Named(c, "gamey patch export wine-mouselook --workspace <folder>");
                var written = await new PatchTools(c.Home()).ExportAsync(Path.GetFullPath(c.Opt("--workspace")), PatchDefinition.Load(file));
                Console.WriteLine(written == file
                    ? $"Updated {Path.GetFileName(file)} (the diff inside it and its sha256). Run  gamey patch check --recipe <recipe>  to verify the whole series."
                    : $"Wrote {written}\nUpdated {Path.GetFileName(file)} (file source and new sha256). Run  gamey patch check --recipe <recipe>  to verify the whole series.");
                return 0;
            }
            default: Console.WriteLine(Usage.Text); return 2;
        }
    }
}
