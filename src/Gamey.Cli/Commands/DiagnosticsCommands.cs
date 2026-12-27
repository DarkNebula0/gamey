using Gamey.Core.Bottles;
using Gamey.Core.Diagnostics;
using Gamey.Core.Games;
using Gamey.Core.Recipes;

namespace Gamey.Cli.Commands;

/// <summary>Looking into a running or finished game: GPU captures, D3DMetal's log, debug tags.</summary>
internal static class DiagnosticsCommands
{
    public static async Task<int> Capture(CliContext c, string bottle, int inSeconds, int milliseconds, string? name)
    {
        // gamey gpu-capture <bottle> [--in <seconds>] [--ms <duration>] [--name <name>]: the running game records a .gputrace
        var b = c.Service().Get(bottle);
        if (!GpuCapture.IsReady(b.Layout.Root) || GpuCapture.NewestLog(b.Layout.Root) is not { } log)
            throw new BottleException($"The game in '{bottle}' isn't running with the debug tag gpu-capture. Start it with:  gamey start {bottle} --debug gpu-capture");
        for (var s = inSeconds; s > 0; s--) { Console.Write($"\r  capturing in {s,2} s … switch to the game now"); await Task.Delay(1000, c.Cancel); }
        if (inSeconds > 0) Console.WriteLine();
        var known = GpuCapture.LineCount(log);
        GpuCapture.Trigger(b.Layout.Root, milliseconds, name);
        Console.WriteLine($"● capture requested ({milliseconds} ms) – the game freezes while Metal writes it (about 1–2 minutes). Don't quit the game.");
        for (var waited = 0; waited < 600; waited++)
        {
            await Task.Delay(1000, c.Cancel);
            var st = GpuCapture.Read(log, known);
            if (st.Failed is { } why) { Console.WriteLine($"✘ capture failed: {why}"); return 1; }
            if (st.Done is { } trace)
            {
                Console.WriteLine($"✔ {trace}  ({GpuCapture.SizeOf(trace) / 1048576.0:F0} MB, complete)");
                Console.WriteLine($"  open it:  open -a Xcode \"{trace}\"");
                return 0;
            }
            if (waited % 10 == 9)
                Console.WriteLine(st.Started is { } path
                    ? $"  … still writing ({GpuCapture.SizeOf(path) / 1048576.0:F0} MB so far, {waited + 1} s)"
                    : $"  … waiting for the game to start the capture ({waited + 1} s)");
        }
        Console.WriteLine($"The capture didn't finish within 10 minutes – see the capture lines in:  gamey gpu-log --bottle {bottle}");
        return 1;
    }

    public static async Task<int> GpuLog(CliContext c, string last, bool raw, string? bottle)
    {
        if (bottle is not null)
        {
            // what the D3DMetal pipeline shim (feature d3dmetal-pso-fix) wrote in this bottle
            var b = c.Service().Get(bottle);
            var shim = PsoShimLog.Read(b.Layout.Root);
            if (shim.Count == 0) Console.WriteLine($"The pipeline shim wrote nothing in '{bottle}' (is it on?  gamey bottle feature add {bottle} d3dmetal-pso-fix).");
            foreach (var s in shim)
            {
                Console.WriteLine($"── pipeline shim: {Path.GetFileName(s.File)}");
                foreach (var st in s.Status) Console.WriteLine($"   {st}");
                foreach (var (kind, n) in s.Cases.OrderByDescending(x => x.Value)) Console.WriteLine($"   case {kind}: {n} distinct pipelines\n      e.g. {s.Examples[kind]}");
                if (s.Repaired > 0) Console.WriteLine($"   repaired (D3DMetal got a fixed copy): {s.Repaired} distinct pipelines");
                foreach (var cap in s.Caps.Where(x => !x.Contains(" feature="))) Console.WriteLine($"   {cap}");
                if (s.ComputeShaders > 0) Console.WriteLine($"   compute shaders: {s.ComputeShaders} distinct, {s.NotableCompute.Count} notable (FSR names / wave size / native16):");
                foreach (var cs in s.NotableCompute.Take(30)) Console.WriteLine($"      {cs}");
                foreach (var q in s.Queries.Where(x => !x.Contains(" submits=")).Concat(s.Queries.Where(x => x.Contains(" submits=")).TakeLast(3))) Console.WriteLine($"   {q}");
                if (s.Viewports.Count > 0) Console.WriteLine($"   render sizes over time ({s.Viewports.Count} lines, every 2 s):");
                foreach (var v in s.Viewports.TakeLast(40)) Console.WriteLine($"      {v}");
                if (s.Summary is not null) Console.WriteLine($"   {s.Summary}");
            }
            Console.WriteLine();
        }
        // D3DMetal writes nothing to Wine's log: its messages are in the macOS unified log (subsystem "D3DMetal").
        var events = await D3DMetalLog.ReadAsync(last, c.Cancel);
        if (raw)
        {
            // every distinct message in full, per process: long compiler text is not cut or grouped
            foreach (var g in events.GroupBy(e => e.Pid))
            {
                Console.WriteLine($"── process {g.Key}");
                foreach (var m in g.GroupBy(e => e.Message).OrderBy(m => m.First().Time))
                    Console.WriteLine($"[{m.Count()}×, {m.First().Message.Length} chars] {m.Key}");
            }
            return 0;
        }
        var reports = D3DMetalLog.Summarize(events);
        if (reports.Count == 0) { Console.WriteLine($"D3DMetal reported nothing in the last {last}."); return 0; }
        foreach (var r in reports)
        {
            var mark = r.Healthy ? "✔" : "✘";
            Console.WriteLine($"{mark} process {r.Pid}  {r.Api}  {r.First.LocalDateTime:HH:mm:ss}–{r.Last.LocalDateTime:HH:mm:ss}  failed pipelines: {r.FailedPipelines}");
            foreach (var (k, v) in r.FailedStages.OrderByDescending(x => x.Value)) Console.WriteLine($"    shader stage failed: {k}  ×{v}");
            foreach (var (k, v) in r.FailedStageDetails.OrderByDescending(x => x.Value)) Console.WriteLine($"      compiler: {k}  ×{v}");
            foreach (var (k, v) in r.Unsupported.OrderByDescending(x => x.Value)) Console.WriteLine($"    unsupported: {k}  ×{v}");
            foreach (var (k, v) in r.Other.OrderByDescending(x => x.Value).Take(8)) Console.WriteLine($"    {k}  ×{v}");
        }
        Console.WriteLine("A failed pipeline is replaced by one that draws nothing (missing or flickering parts of the picture).");
        if (reports.Any(r => r.DetailsRedacted))
            Console.WriteLine("The compiler text was hidden by macOS as <private>: enable private data for D3DMetal (docs/d3dmetal-logging.md), then run the game again.");
        return reports.All(r => r.Healthy) ? 0 : 1;
    }

    public static int DebugList(CliContext c, string? bottle, bool json)
    {
        // gamey debug list [<bottle>]: every debug tag; for a bottle, which are on and which features they would bring in
        var catalog = new RecipeResolver(c.Recipes).DebugCatalog();
        Bottle? b = bottle is null ? null : c.Service().Get(bottle);
        if (json) { Console.WriteLine(StatusJson.Write(StatusJson.DebugTags(catalog, b))); return 0; }
        var on = b?.Config.Settings.DebugTags ?? [];
        var used = b?.Config.Settings.Features.Select(f => f.Name).ToHashSet() ?? [];
        foreach (var g in catalog.GroupBy(t => t.Feature))
        {
            Console.WriteLine(b is null || used.Contains(g.Key) ? g.Key : $"{g.Key}   (not used by {b.Slug}: switching a tag on brings it in)");
            foreach (var t in g) Console.WriteLine($"  {(on.Contains(t.FullName) ? "●" : " ")} {t.Tag,-18} {t.Kind,-5} {t.Description}");
        }
        Console.WriteLine();
        Console.WriteLine(b is null
            ? "For one run:  gamey start <bottle> --debug <tag>[,<tag>]     For a bottle:  gamey bottle debug on <bottle> <tag>…"
            : $"For one run:  gamey start {b.Slug} --debug <tag>[,<tag>]     Keep it on:  gamey bottle debug on {b.Slug} <tag>…   (● = on)");
        return 0;
    }
}
