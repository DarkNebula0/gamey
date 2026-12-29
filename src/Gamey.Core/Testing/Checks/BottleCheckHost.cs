using System.Globalization;
using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Util;

namespace Gamey.Core.Testing.Checks;

/// <summary>
/// Collects the facts for the Metal checks from the real thing: runs the probe inside the bottle, looks at the running Wine process
/// from outside, runs the same probe on plain Wine as a control, and asks the Mac about itself and its developer tools.
/// </summary>
public sealed class BottleCheckHost(BottleService service, ProbeTools tools) : ICheckHost
{
    private static readonly string[] MetalEnvironment =
        ["CX_GRAPHICS_BACKEND", "CX_ACTIVE_GRAPHICS_BACKEND", "D3DMETAL_FRAMEWORK_PATH", "CX_APPLEGPTK_LIBD3DSHARED_PATH", "MTL_HUD_ENABLED", "MTL_HUD_DISABLE_MENU_BAR"];

    public async Task<CollectedFacts> CollectAsync(TestDefinition test, string slug, CheckRunOptions options, CancellationToken ct)
    {
        void Say(string m) => options.Progress?.Invoke(m);
        var bottle = service.Get(slug);
        var settings = bottle.Config.Settings;
        var c = new CheckContext();

        // ---- the Mac
        Say("asking the Mac about itself…");
        c.Mac = await MacAsync(test, ct).ConfigureAwait(false);

        // ---- the bottle: which Wine, which environment (or, for the developer switch, a bottle without Metal)
        var baseWine = settings.Engine is not null && settings.EngineFingerprint is not null
            ? new EngineStore(service.Home).WineFor(settings.Engine, settings.EngineFingerprint) : null;
        var plain = new RunOptions { WineOverride = baseWine, RemoveEnvironment = MetalEnvironment };
        var mainOptions = options.UseBaseEngine ? plain : new RunOptions();
        var plan = await service.PlanAsync(slug, mainOptions, ct).ConfigureAwait(false);
        c.WineProgram = plan.Wine;
        c.BaseWineProgram = baseWine;
        c.Environment = plan.Env;
        c.HudRequested = plan.Bottle.Config.PerformanceDisplay ?? settings.Features.Any(f => f.Name == "metal" && f.Options.Contains("hud"));
        var use = settings.Runtimes.FirstOrDefault(r => r.Name == c.RuntimeName);
        c.RuntimeOptions = use?.Options ?? [];

        // ---- the runtime and what the engine copy holds
        string? runtimeLine = null, runtimeFiles = null;
        if (use is not null)
        {
            var store = new RuntimeStore(service.Home);
            c.RuntimeVersion = use.Version;
            runtimeLine = $"{use.Name} {use.Version}";
            if (store.IsImported(use.Name, use.Version))
            {
                Say("checking the imported D3DMetal files…");
                c.RuntimeDir = store.DirFor(use.Name, use.Version);
                c.RecordedHashes = RuntimeManifest.Recorded(c.RuntimeDir);
                c.ActualHashes = await Task.Run(() => RuntimeManifest.Compute(c.RuntimeDir), ct).ConfigureAwait(false);
                runtimeFiles = $"{c.ActualHashes.Count} files";
                c.FrameworkVersion = await FrameworkVersionAsync(c.RuntimeDir, ct).ConfigureAwait(false);
                if (plan.Wine.Contains("+d3dmetal", StringComparison.Ordinal))
                {
                    var engineDir = Path.GetDirectoryName(Path.GetDirectoryName(plan.Wine))!;
                    c.EngineCopyHashes = await Task.Run(() => c.RecordedHashes.Keys.Where(k => k.StartsWith("lib/", StringComparison.Ordinal))
                        .ToDictionary(k => k, k => File.Exists(Path.Combine(engineDir, k)) ? RuntimeManifest.Hash(Path.Combine(engineDir, k)) : null), ct).ConfigureAwait(false);
                }
            }
        }
        if (baseWine is not null)
        {
            var baseD3d11 = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(baseWine))!, RuntimeOverlay.WindowsDllDir, "d3d11.dll");
            if (File.Exists(baseD3d11)) c.BaseEngineD3d11Sha = RuntimeManifest.Hash(baseD3d11);
        }

        // ---- the probe, inside the bottle, held open while we look at the process
        var probeExe = await tools.EnsureProgramAsync(test, ct).ConfigureAwait(false);
        var dir = Path.Combine(bottle.Layout.Logs, "tests");
        Directory.CreateDirectory(dir);
        var tag = $"{test.Id}-{DateTime.Now:HHmmssfff}";
        Say("running the probe inside the bottle…");
        var prefix = options.UseBaseEngine ? await ScratchPrefixAsync(slug, plain, Say, ct).ConfigureAwait(false) : null;
        (c.Probe, c.MappedImages, c.InProcessNote) = await RunProbeAsync(slug, probeExe, Path.Combine(dir, tag), 4, options.UseBaseEngine ? plain with { PrefixOverride = prefix, LogName = "test-" + tag } : new RunOptions { LogName = "test-" + tag }, inspect: true, ct).ConfigureAwait(false);

        // ---- the control: the same program on plain Wine, in a prefix made by plain Wine
        if (baseWine is not null)
        {
            Say("running the control on plain Wine…");
            var controlPrefix = prefix ?? await ScratchPrefixAsync(slug, plain, Say, ct).ConfigureAwait(false);
            var (control, _, _) = await RunProbeAsync(slug, probeExe, Path.Combine(dir, tag + "-control"), 0,
                plain with { PrefixOverride = controlPrefix, LogName = "test-" + tag + "-control" }, inspect: false, ct).ConfigureAwait(false);
            c.Control = control;
        }

        // ---- developer tools
        Say("looking for the Metal developer tools…");
        c.MetalCompiler = await MetalCompilerAsync(dir, tag, ct).ConfigureAwait(false);
        c.ShaderConverter = await RunToolAsync(await FindToolAsync("metal-shaderconverter", ct).ConfigureAwait(false), ["--version"], ct).ConfigureAwait(false);
        c.GpuCapture = await RunToolAsync("/usr/bin/gpucapture", ["list"], ct).ConfigureAwait(false);

        return new CollectedFacts(c, settings.Engine, settings.EngineFingerprint, runtimeLine, runtimeFiles);
    }

    // ---------------------------------------------------------------- the Mac

    private async Task<MacFacts> MacAsync(TestDefinition test, CancellationToken ct)
    {
        var f = new MacFacts();
        if (string.IsNullOrWhiteSpace(test.Driver)) return f;
        var exe = await tools.EnsureDriverAsync(test, ct).ConfigureAwait(false);
        var r = await Proc.RunAsync(exe, [], ct: ct).ConfigureAwait(false);
        var p = ProbeFacts.Parse(r.Stdout);
        f.Architecture = p.Get("mac.architecture") ?? "";
        f.MacOsVersion = p.Get("mac.macos") ?? "";
        f.Chip = p.Get("mac.chip") ?? "";
        f.GpuName = p.Get("mac.metal_device") ?? "";
        f.HasMetalDevice = f.GpuName.Length > 0;
        f.UnifiedMemory = p.Get("mac.unified_memory") == "1";
        f.MemoryMb = long.TryParse(p.Get("mac.memory_mb"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mb) ? mb : 0;
        f.RosettaInstalled = p.Get("mac.rosetta") == "1";
        return f;
    }

    // ---------------------------------------------------------------- inside the bottle

    private async Task<(ProbeFacts, IReadOnlyList<string>?, string?)> RunProbeAsync(string slug, string exe, string basePath, int holdSeconds, RunOptions options, bool inspect, CancellationToken ct)
    {
        var result = basePath + ".txt";
        var ready = basePath + ".ready";
        foreach (var f in new[] { result, ready }) if (File.Exists(f)) File.Delete(f);
        var run = service.RunAsync(slug, exe, [result, ready, holdSeconds.ToString(CultureInfo.InvariantCulture)], options with { Timeout = TimeSpan.FromSeconds(holdSeconds + 120) }, ct);

        IReadOnlyList<string>? images = null;
        string? note = null;
        if (inspect)
        {
            var until = DateTime.UtcNow.AddSeconds(90);
            while (!File.Exists(ready) && !run.IsCompleted && DateTime.UtcNow < until) await Task.Delay(100, ct).ConfigureAwait(false);
            if (File.Exists(ready)) (images, note) = await MappedImagesAsync(Path.GetFileName(exe), ct).ConfigureAwait(false);
            else note = "The probe never signalled that it was ready, so the process wasn't inspected.";
        }
        var r = await run.ConfigureAwait(false);
        var text = File.Exists(result) ? await File.ReadAllTextAsync(result, ct).ConfigureAwait(false) : "";
        var facts = ProbeFacts.Parse(text.Length > 0 ? text : r.Output, r.ExitCode, ran: text.Length > 0);
        if (text.Length == 0) facts.Output = r.Output;
        return (facts, images, note);
    }

    /// <summary>The files the running Wine process has loaded, as the Mac itself reports them (lsof), independent of what the probe says.</summary>
    private static async Task<(IReadOnlyList<string>?, string?)> MappedImagesAsync(string exeName, CancellationToken ct)
    {
        var ps = await Proc.RunAsync("/bin/ps", ["-axo", "pid=,args="], ct: ct).ConfigureAwait(false);
        var pids = ps.Stdout.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Contains(exeName, StringComparison.Ordinal) && !l.Contains("dotnet", StringComparison.Ordinal) && !l.Contains("Gamey.Cli", StringComparison.Ordinal) && !l.Contains(" ps ", StringComparison.Ordinal))
            .Select(l => l.Split(' ', 2)[0])
            .Where(p => int.TryParse(p, out _))
            .ToList();
        if (pids.Count == 0) return (null, $"No running process for {exeName} was found to inspect.");
        var lsof = await Proc.RunAsync("/usr/sbin/lsof", ["-nP", "-p", string.Join(',', pids), "-Fn"], ct: ct).ConfigureAwait(false);
        var names = lsof.Stdout.Split('\n').Where(l => l.StartsWith("n/", StringComparison.Ordinal)).Select(l => l[1..]).Distinct().ToList();
        if (names.Count == 0) return (null, $"lsof showed nothing for the Wine process ({lsof.Tail(2)}), so it couldn't be inspected.");
        return (names, null);
    }

    /// <summary>A prefix made by the plain engine, kept in the bottle's tests folder and reused until the plain engine changes.</summary>
    private async Task<string> ScratchPrefixAsync(string slug, RunOptions plain, Action<string> say, CancellationToken ct)
    {
        var bottle = service.Get(slug);
        var prefix = Path.Combine(bottle.Layout.Root, "tests", "plain-wine-prefix");
        var stamp = Path.Combine(prefix, ".gamey-engine");
        var want = plain.WineOverride ?? "";
        if (File.Exists(Path.Combine(prefix, "system.reg")) && File.Exists(stamp) && File.ReadAllText(stamp) == want) return prefix;
        say("making a plain-Wine prefix for the control (once)…");
        if (Directory.Exists(prefix)) Directory.Delete(prefix, true);
        Directory.CreateDirectory(prefix);
        var r = await service.RunAsync(slug, "wineboot", ["--init"],
            plain with { PrefixOverride = prefix, LogName = "test-control-prefix", ExtraEnvironment = new Dictionary<string, string> { ["WINEDLLOVERRIDES"] = "mscoree,mshtml=" }, Timeout = TimeSpan.FromMinutes(5) }, ct).ConfigureAwait(false);
        if (!File.Exists(Path.Combine(prefix, "system.reg"))) throw new BottleException($"Couldn't make a plain-Wine prefix for the control:\n{r.Output}");
        await File.WriteAllTextAsync(stamp, want, ct).ConfigureAwait(false);
        return prefix;
    }

    // ---------------------------------------------------------------- developer tools

    private static async Task<string?> FindToolAsync(string name, CancellationToken ct)
    {
        foreach (var d in new[] { "/usr/local/bin", "/opt/homebrew/bin", "/usr/bin", "/Applications/Metal Shader Converter.app/Contents/MacOS" })
            if (File.Exists(Path.Combine(d, name))) return Path.Combine(d, name);
        var r = await Proc.RunAsync("/usr/bin/which", [name], ct: ct).ConfigureAwait(false);
        return r.Ok && r.Stdout.Trim().Length > 0 ? r.Stdout.Trim() : null;
    }

    private static async Task<ToolRun> RunToolAsync(string? exe, string[] args, CancellationToken ct)
    {
        if (exe is null || !File.Exists(exe)) return ToolRun.Missing("not found on this Mac");
        var r = await Proc.RunAsync(exe, args, ct: ct).ConfigureAwait(false);
        return new ToolRun(true, r.ExitCode, (r.Stdout + r.Stderr).Trim());
    }

    /// <summary>Compiles a five-line Metal shader to a library. Xcode ships the compiler as a separate download that may be missing.</summary>
    private static async Task<ToolRun> MetalCompilerAsync(string dir, string tag, CancellationToken ct)
    {
        var src = Path.Combine(dir, tag + "-shader.metal");
        var air = Path.Combine(dir, tag + "-shader.air");
        var lib = Path.Combine(dir, tag + "-shader.metallib");
        await File.WriteAllTextAsync(src, "#include <metal_stdlib>\nusing namespace metal;\nkernel void add(device float* a [[buffer(0)]], uint i [[thread_position_in_grid]]) { a[i] += 1.0; }\n", ct).ConfigureAwait(false);
        var find = await Proc.RunAsync("/usr/bin/xcrun", ["--find", "metal"], ct: ct).ConfigureAwait(false);
        if (!find.Ok) return ToolRun.Missing((find.Stdout + find.Stderr).Trim());
        var c1 = await Proc.RunAsync("/usr/bin/xcrun", ["metal", "-c", src, "-o", air], ct: ct).ConfigureAwait(false);
        if (c1.ExitCode != 0 || !File.Exists(air)) return new ToolRun(true, c1.ExitCode == 0 ? 1 : c1.ExitCode, (c1.Stdout + c1.Stderr).Trim());
        var c2 = await Proc.RunAsync("/usr/bin/xcrun", ["metallib", air, "-o", lib], ct: ct).ConfigureAwait(false);
        return new ToolRun(true, c2.ExitCode, (c2.Stdout + c2.Stderr).Trim().Length > 0 ? (c2.Stdout + c2.Stderr).Trim() : "compiled add.metal to a .metallib", File.Exists(lib));
    }

    private static async Task<string?> FrameworkVersionAsync(string runtimeDir, CancellationToken ct)
    {
        var plist = Path.Combine(runtimeDir, "lib/external/D3DMetal.framework/Resources/Info.plist");
        if (!File.Exists(plist)) return null;
        var r = await Proc.RunAsync("/usr/bin/plutil", ["-extract", "CFBundleShortVersionString", "raw", "-o", "-", plist], ct: ct).ConfigureAwait(false);
        return r.Ok ? r.Stdout.Trim() : null;
    }
}
