using System.Globalization;

namespace Gamey.Core.Testing.Checks;

/// <summary>
/// The built-in checks that decide whether Metal (Apple's D3DMetal) is available and usable in a bottle. Each is a plain function of
/// the collected <see cref="CheckContext"/>, so it can be tested with invented data that should make it pass and data that should make it fail.
/// </summary>
public static class MetalChecks
{
    public sealed record Info(string Id, string Title);

    public static readonly IReadOnlyList<Info> All =
    [
        new("mac_gpu", "This Mac can do Metal"),
        new("runtime_imported", "Apple's D3DMetal is imported and unchanged"),
        new("engine_has_runtime", "The bottle's Wine carries Apple's files"),
        new("environment", "The bottle starts programs with D3DMetal switched on"),
        new("d3d11_device", "DirectX 11 device through D3DMetal"),
        new("d3d12_device", "DirectX 12 device through D3DMetal"),
        new("d3dmetal_in_process", "D3DMetal is really loaded in the running process"),
        new("d3d11_render", "The GPU draws and the result comes back"),
        new("d3d11_draw", "A shader-compiled quad is drawn"),
        new("stock_wine_fails", "Without D3DMetal the same program fails (the control)"),
        new("dev_metal_compiler", "Metal shader compiler (Xcode Metal Toolchain)"),
        new("dev_shader_converter", "Metal Shader Converter"),
        new("dev_gpu_capture", "GPU capture tool"),
    ];

    public static IEnumerable<string> KnownIds => All.Select(a => a.Id);
    public static string TitleOf(string id) => All.FirstOrDefault(a => a.Id == id)?.Title ?? id;

    public static CheckResult Evaluate(string id, CheckContext c) => id switch
    {
        "mac_gpu" => MacGpu(c),
        "runtime_imported" => RuntimeImported(c),
        "engine_has_runtime" => EngineHasRuntime(c),
        "environment" => Environment(c),
        "d3d11_device" => Device11(c),
        "d3d12_device" => Device12(c),
        "d3dmetal_in_process" => InProcess(c),
        "d3d11_render" => Render(c),
        "d3d11_draw" => Draw(c),
        "stock_wine_fails" => Control(c),
        "dev_metal_compiler" => Tool(c.MetalCompiler, "Metal compiler", "Metal compiler built a shader library.",
            "Install the Metal Toolchain:  xcodebuild -downloadComponent MetalToolchain"),
        "dev_shader_converter" => Tool(c.ShaderConverter, "Metal Shader Converter", "Metal Shader Converter runs.",
            "Install “Metal Shader Converter 4.0 beta 3.pkg” from Apple's toolkit disk image (it asks for your admin password)."),
        "dev_gpu_capture" => Tool(c.GpuCapture, "gpucapture", "gpucapture runs. (Capturing Wine needs System Integrity Protection off, per Apple's README – Gamey never changes that.)",
            "gpucapture comes with macOS 27 or later."),
        _ => CheckResult.Skip($"There is no built-in check called '{id}'."),
    };

    // ------------------------------------------------------------ the Mac

    private static CheckResult MacGpu(CheckContext c)
    {
        var m = c.Mac;
        if (m is null) return CheckResult.Skip("The Mac wasn't inspected.");
        var evidence = new List<string>
        {
            $"chip: {Or(m.Chip)}", $"architecture: {Or(m.Architecture)}", $"macOS: {Or(m.MacOsVersion)}",
            $"Metal device: {(m.HasMetalDevice ? m.GpuName : "none")}", $"unified memory: {m.UnifiedMemory}", $"memory: {m.MemoryMb} MB",
            $"Rosetta: {(m.RosettaInstalled ? "installed" : "not installed")}",
        };
        var problems = new List<string>();
        if (!m.Architecture.Contains("arm64", StringComparison.OrdinalIgnoreCase)) problems.Add("this isn't an Apple silicon Mac");
        if (!(MajorOf(m.MacOsVersion) >= 15)) problems.Add($"macOS {Or(m.MacOsVersion)} is older than 15 (Sequoia), which Apple requires");
        if (!m.HasMetalDevice) problems.Add("no Metal device was found");
        if (!m.RosettaInstalled) problems.Add("Rosetta isn't installed (Wine here is an Intel build)");
        return problems.Count == 0
            ? CheckResult.Pass($"{m.GpuName} on macOS {m.MacOsVersion}, Rosetta present.", evidence.ToArray())
            : new CheckResult { Status = CheckStatus.Fail, Summary = string.Join("; ", problems) + ".", Evidence = evidence, Fix = m.RosettaInstalled ? null : "softwareupdate --install-rosetta" };
    }

    // ------------------------------------------------------------ the files

    private static CheckResult RuntimeImported(CheckContext c)
    {
        if (c.RuntimeDir is null || c.RuntimeVersion is null)
            return CheckResult.Fail($"{c.RuntimeName} isn't imported.", $"gamey runtime get {c.RuntimeName}");
        var evidence = new List<string> { $"runtime: {c.RuntimeName} {c.RuntimeVersion}", $"folder: {c.RuntimeDir}" };
        if (c.FrameworkVersion is not null) evidence.Add($"D3DMetal.framework version: {c.FrameworkVersion}");
        if (c.RecordedHashes is null || c.RecordedHashes.Count == 0)
            return new CheckResult { Status = CheckStatus.Fail, Summary = "This import has no recorded checksums, so it can't be shown to be unchanged.", Evidence = evidence,
                Fix = $"Import it again: delete the folder above, then  gamey runtime get {c.RuntimeName}" };
        var actual = c.ActualHashes ?? new Dictionary<string, string>();
        var changed = c.RecordedHashes.Where(r => actual.TryGetValue(r.Key, out var a) && a != r.Value).Select(r => r.Key).ToList();
        var gone = c.RecordedHashes.Keys.Where(k => !actual.ContainsKey(k)).ToList();
        var extra = actual.Keys.Where(k => !c.RecordedHashes.ContainsKey(k)).ToList();
        evidence.Add($"files: {c.RecordedHashes.Count} recorded, {actual.Count} present");
        if (changed.Count + gone.Count + extra.Count == 0)
            return CheckResult.Pass($"All {actual.Count} files match the checksums recorded at import.", evidence.ToArray());
        evidence.AddRange(changed.Take(5).Select(f => $"changed: {f}"));
        evidence.AddRange(gone.Take(5).Select(f => $"missing: {f}"));
        evidence.AddRange(extra.Take(5).Select(f => $"unexpected: {f}"));
        return new CheckResult { Status = CheckStatus.Fail, Summary = $"{changed.Count} file(s) changed, {gone.Count} missing, {extra.Count} unexpected since the import.", Evidence = evidence,
            Fix = $"Import it again:  gamey runtime get {c.RuntimeName}" };
    }

    private static CheckResult EngineHasRuntime(CheckContext c)
    {
        if (c.WineProgram is null) return CheckResult.Fail("The bottle has no Wine program yet.", "gamey bottle init <bottle>");
        var evidence = new List<string> { $"wine: {c.WineProgram}" };
        if (c.BaseWineProgram is not null) evidence.Add($"built engine: {c.BaseWineProgram}");
        if (!c.WineProgram.Contains("+d3dmetal", StringComparison.Ordinal))
            return new CheckResult { Status = CheckStatus.Fail, Summary = "The bottle runs on the plain engine, not the copy that carries Apple's files.", Evidence = evidence,
                Fix = "Initialize the bottle again (gamey bottle init <bottle>) after importing D3DMetal." };
        if (c.RecordedHashes is null || c.RecordedHashes.Count == 0) return CheckResult.Skip("No recorded checksums to compare the engine copy with (see the import check).");
        if (c.EngineCopyHashes is null) return CheckResult.Skip("The engine copy wasn't inspected.");
        var libFiles = c.RecordedHashes.Where(r => r.Key.StartsWith("lib/", StringComparison.Ordinal)).ToList();
        var bad = libFiles.Where(r => !c.EngineCopyHashes.TryGetValue(r.Key, out var h) || h != r.Value).Select(r => r.Key).ToList();
        evidence.Add($"runtime files compared: {libFiles.Count}");
        if (bad.Count > 0)
        {
            evidence.AddRange(bad.Take(8).Select(f => $"different or missing in the engine copy: {f}"));
            return new CheckResult { Status = CheckStatus.Fail, Summary = $"{bad.Count} of {libFiles.Count} runtime files are not identical in the engine copy.", Evidence = evidence,
                Fix = "Initialize the bottle again; Gamey rebuilds the engine copy." };
        }
        // Wine's own Direct3D must have been replaced, and the original engine must be untouched.
        var runtimeD3d11 = c.RecordedHashes.TryGetValue("lib/wine/x86_64-windows/d3d11.dll", out var rd) ? rd : null;
        if (runtimeD3d11 is not null)
        {
            if (c.BaseEngineD3d11Sha is null) return CheckResult.Skip("The built engine's d3d11.dll wasn't found to compare with.");
            evidence.Add($"d3d11.dll – Apple: {Short(runtimeD3d11)}, built engine: {Short(c.BaseEngineD3d11Sha)}");
            if (c.BaseEngineD3d11Sha == runtimeD3d11)
                return new CheckResult { Status = CheckStatus.Fail, Summary = "The built engine already has Apple's d3d11.dll, so the test can't show the overlay replaced Wine's own.", Evidence = evidence };
        }
        return CheckResult.Pass($"All {libFiles.Count} runtime files are identical in the engine copy; the built engine itself still has Wine's own d3d11.dll.", evidence.ToArray());
    }

    private static readonly string[] RequiredPathVariables = ["D3DMETAL_FRAMEWORK_PATH", "CX_APPLEGPTK_LIBD3DSHARED_PATH"];

    private static CheckResult Environment(CheckContext c)
    {
        var env = c.Environment;
        var evidence = new List<string>();
        var problems = new List<string>();
        foreach (var key in new[] { "CX_GRAPHICS_BACKEND", "CX_ACTIVE_GRAPHICS_BACKEND" })
        {
            evidence.Add($"{key}={Show(env, key)}");
            if (!env.TryGetValue(key, out var v) || v != "d3dmetal") problems.Add($"{key} isn't 'd3dmetal'");
        }
        foreach (var key in RequiredPathVariables)
        {
            evidence.Add($"{key}={Show(env, key)}");
            if (!env.TryGetValue(key, out var v) || string.IsNullOrWhiteSpace(v)) problems.Add($"{key} isn't set");
            else if (!c.PathExists(v)) problems.Add($"{key} points at something that doesn't exist");
        }
        evidence.Add($"DYLD_FALLBACK_LIBRARY_PATH={Show(env, "DYLD_FALLBACK_LIBRARY_PATH")}");
        if (!env.TryGetValue("DYLD_FALLBACK_LIBRARY_PATH", out var dyld) || !dyld.Split(':').Any(p => p.EndsWith("/lib/external", StringComparison.Ordinal)))
            problems.Add("DYLD_FALLBACK_LIBRARY_PATH doesn't include the folder with libd3dshared.dylib");
        if (c.HudRequested)
        {
            evidence.Add($"MTL_HUD_ENABLED={Show(env, "MTL_HUD_ENABLED")}");
            if (!env.TryGetValue("MTL_HUD_ENABLED", out var hud) || hud != "1") problems.Add("the recipe asked for Apple's performance overlay but MTL_HUD_ENABLED isn't 1");
        }
        return problems.Count == 0
            ? CheckResult.Pass("Backend, library paths and (if asked for) the overlay are set, and the paths exist.", evidence.ToArray())
            : new CheckResult { Status = CheckStatus.Fail, Summary = string.Join("; ", problems) + ".", Evidence = evidence, Fix = "Does the recipe use the 'metal' feature?" };
    }

    // ------------------------------------------------------------ inside Wine

    private static string[] SoftwareAdapters => ["warp", "software", "llvmpipe", "basic render", "swiftshader", "wine"];

    private static CheckResult Device11(CheckContext c)
    {
        var p = c.Probe;
        if (p is null || !p.Ran) return CheckResult.Skip("The test program didn't run in the bottle.");
        var hr = p.Get("d3d11.hr");
        if (hr is null) return CheckResult.Fail("The test program didn't report a DirectX 11 result.", null, Tail(p.Output).ToArray());
        var level = HexOrNull(p.Get("d3d11.feature_level"));
        var desc = p.Get("adapter.description") ?? "";
        var evidence = new List<string> { $"D3D11CreateDevice: {hr}", $"feature level: {FormatLevel(level)}", $"adapter: {Or(desc)}", $"vendor id: {Or(p.Get("adapter.vendor"))}", $"video memory: {Or(p.Get("adapter.vram_mb"))} MB" };
        if (HexOrNull(hr) != 0) return new CheckResult { Status = CheckStatus.Fail, Summary = $"Creating a DirectX 11 device failed ({hr}).", Evidence = evidence };
        if (level is null or < 0xb000) return new CheckResult { Status = CheckStatus.Fail, Summary = $"The device only reaches feature level {FormatLevel(level)}; games need 11_0.", Evidence = evidence };
        if (SoftwareAdapters.Any(s => desc.Contains(s, StringComparison.OrdinalIgnoreCase)))
            return new CheckResult { Status = CheckStatus.Fail, Summary = $"The adapter '{desc}' looks like software rendering, not the GPU.", Evidence = evidence };
        return CheckResult.Pass($"Device created at feature level {FormatLevel(level)} on '{desc}'.", evidence.ToArray());
    }

    private static CheckResult Device12(CheckContext c)
    {
        var p = c.Probe;
        if (p is null || !p.Ran) return CheckResult.Skip("The test program didn't run in the bottle.");
        var hr = p.Get("d3d12.hr");
        if (hr is null) return CheckResult.Fail("The test program didn't report a DirectX 12 result.", null, Tail(p.Output).ToArray());
        var level = HexOrNull(p.Get("d3d12.feature_level"));
        var evidence = new List<string> { $"D3D12CreateDevice: {hr}", $"feature level: {FormatLevel(level)}", $"command queue: {Or(p.Get("d3d12.queue"))}", $"fence signalled and waited on: {Or(p.Get("d3d12.fence"))}" };
        if (HexOrNull(hr) != 0) return new CheckResult { Status = CheckStatus.Fail, Summary = $"Creating a DirectX 12 device failed ({hr}).", Evidence = evidence };
        if (level is null or < 0xc000) return new CheckResult { Status = CheckStatus.Fail, Summary = $"The device only reaches feature level {FormatLevel(level)}; DirectX 12 games need 12_0.", Evidence = evidence };
        if (p.Get("d3d12.queue") != "ok") return new CheckResult { Status = CheckStatus.Fail, Summary = "A DirectX 12 command queue couldn't be created.", Evidence = evidence };
        if (p.Get("d3d12.fence") != "ok") return new CheckResult { Status = CheckStatus.Fail, Summary = "The GPU didn't signal a fence: submitted work never finished.", Evidence = evidence };
        return CheckResult.Pass($"Device at feature level {FormatLevel(level)}; a command queue ran and its fence completed.", evidence.ToArray());
    }

    private static CheckResult InProcess(CheckContext c)
    {
        if (c.Probe is null || !c.Probe.Ran) return CheckResult.Skip("The test program didn't run in the bottle.");
        if (c.MappedImages is null) return CheckResult.Skip(c.InProcessNote ?? "The running process couldn't be inspected, so this is not proven.");
        var wineDir = c.WineProgram is null ? null : Path.GetDirectoryName(Path.GetDirectoryName(c.WineProgram));
        var images = c.MappedImages;
        string? Find(string needle) => images.FirstOrDefault(i => i.Contains(needle, StringComparison.Ordinal));
        // What the running process really loads (looked at, not assumed): Apple's framework and shared library, and Apple's Windows-side
        // Direct3D modules taken from the bottle's engine copy. (Apple's d3d11.so from the disk image is NOT part of that path.)
        var wanted = new (string Label, string? Path)[]
        {
            ("D3DMetal.framework", Find("D3DMetal.framework/Versions/A/D3DMetal") ?? Find("D3DMetal.framework/D3DMetal")),
            ("libd3dshared.dylib", Find("libd3dshared.dylib")),
            ("Apple's d3d11.dll", Find("x86_64-windows/d3d11.dll")),
            ("Apple's dxgi.dll", Find("x86_64-windows/dxgi.dll")),
        };
        var evidence = new List<string> { $"files the process has open or mapped: {images.Count}" };
        evidence.AddRange(wanted.Select(w => $"{w.Label}: {w.Path ?? "not loaded"}"));
        // Seen, but not required: further proof that Apple's translation is doing the work.
        var converter = Find("libmetalirconverter.dylib");
        var cache = images.FirstOrDefault(i => i.Contains("/d3dm/", StringComparison.Ordinal) && i.Contains("shaders.cache", StringComparison.Ordinal));
        evidence.Add($"Apple's Metal shader converter library: {converter ?? "not seen"}");
        evidence.Add($"D3DMetal's shader cache for this program: {(cache is null ? "not seen" : Path.GetDirectoryName(cache))}");

        var missing = wanted.Where(w => w.Path is null).Select(w => w.Label).ToList();
        if (missing.Count > 0) return new CheckResult { Status = CheckStatus.Fail, Summary = $"The running process has not loaded: {string.Join(", ", missing)}.", Evidence = evidence };
        if (wineDir is not null)
        {
            var outside = wanted.Where(w => !w.Path!.StartsWith(wineDir, StringComparison.Ordinal)).ToList();
            if (outside.Count > 0)
                return new CheckResult { Status = CheckStatus.Fail, Summary = "D3DMetal is loaded, but not from the bottle's engine copy.", Evidence = evidence.Concat(outside.Select(o => $"from elsewhere: {o.Path}")).ToList() };
        }
        return CheckResult.Pass("D3DMetal, libd3dshared and Apple's d3d11.dll / dxgi.dll are loaded in the running Wine process, all from the bottle's engine copy.", evidence.ToArray());
    }

    private static CheckResult Render(CheckContext c)
    {
        var p = c.Probe;
        if (p is null || !p.Ran) return CheckResult.Skip("The test program didn't run in the bottle.");
        var got = p.Get("render.pixel"); var want = p.Get("render.expected");
        if (got is null || want is null) return CheckResult.Fail("The test program didn't report a rendering result.", null, Tail(p.Output).ToArray());
        var evidence = new List<string> { $"cleared to {want}, read back {got}", $"buffer round trip: {Or(p.Get("render.buffer"))}" };
        if (p.Get("render.loop_ms") is { } ms && p.Get("render.loop_n") is { } n)
            evidence.Add($"{n} clear+copy+read-back cycles took {ms} ms (information only, no pass/fail on speed)");
        if (!SamePixel(got, want, 1)) return new CheckResult { Status = CheckStatus.Fail, Summary = $"The GPU returned {got} but {want} was drawn.", Evidence = evidence };
        if (p.Get("render.buffer") != "ok") return new CheckResult { Status = CheckStatus.Fail, Summary = "Data copied through the GPU came back different.", Evidence = evidence };
        return CheckResult.Pass("A colour drawn on the GPU and a data buffer both came back exactly as sent.", evidence.ToArray());
    }

    private static CheckResult Draw(CheckContext c)
    {
        var p = c.Probe;
        if (p is null || !p.Ran) return CheckResult.Skip("The test program didn't run in the bottle.");
        var status = p.Get("draw.status");
        if (status is null) return CheckResult.Skip("The test program doesn't report a draw test.");
        if (status.StartsWith("skipped", StringComparison.Ordinal)) return CheckResult.Skip("Not measured – " + status.Replace("skipped:", "").Trim());
        var got = p.Get("draw.pixel"); var want = p.Get("draw.expected");
        var evidence = new List<string> { $"status: {status}", $"drawn pixel: {Or(got)} (expected {Or(want)})" };
        if (status != "ok" || got is null || want is null || !SamePixel(got, want, 2))
            return new CheckResult { Status = CheckStatus.Fail, Summary = "The shader-compiled quad didn't come out as drawn.", Evidence = evidence };
        return CheckResult.Pass("A shader compiled by Wine drew a quad and its pixels came back correct.", evidence.ToArray());
    }

    private static CheckResult Control(CheckContext c)
    {
        var p = c.Control;
        if (p is null) return CheckResult.Skip("The control run wasn't made, so this test can't show it tells D3DMetal from plain Wine.");
        var hr = p.Get("d3d11.hr");
        var evidence = new List<string> { $"plain engine, D3DMetal switched off: D3D11CreateDevice {Or(hr)}", $"adapter: {Or(p.Get("adapter.description"))}" };
        if (!p.Ran || hr is null) return CheckResult.Skip("The control program didn't report a result.");
        if (HexOrNull(hr) == 0)
            return new CheckResult { Status = CheckStatus.Fail, Summary = "TEST INVALID: plain Wine without D3DMetal also created a device, so this test can't tell Metal from software rendering.", Evidence = evidence };
        return CheckResult.Pass($"Plain Wine without D3DMetal fails the same program ({hr}), so a success with D3DMetal means something.", evidence.ToArray());
    }

    // ------------------------------------------------------------ developer tools

    private static CheckResult Tool(ToolRun? run, string name, string okSummary, string fix)
    {
        if (run is null) return CheckResult.Skip($"{name} wasn't looked for.");
        var evidence = Tail(run.Output).ToArray();
        if (!run.Found) return new CheckResult { Status = CheckStatus.Fail, Summary = $"{name} is not installed.", Fix = fix, Evidence = evidence.ToList() };
        if (!run.Ok) return new CheckResult { Status = CheckStatus.Fail, Summary = $"{name} is there but doesn't work (exit code {run.ExitCode}).", Fix = fix, Evidence = evidence.ToList() };
        return CheckResult.Pass(okSummary, evidence);
    }

    // ------------------------------------------------------------ helpers

    private static string Or(string? s) => string.IsNullOrWhiteSpace(s) ? "unknown" : s;
    private static string Short(string sha) => sha.Length > 12 ? sha[..12] : sha;
    private static string Show(IReadOnlyDictionary<string, string> env, string key) => env.TryGetValue(key, out var v) ? v : "(not set)";
    private static int MajorOf(string v) => int.TryParse(v.Split('.')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : 0;

    private static long? HexOrNull(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return long.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static string FormatLevel(long? level) => level is null ? "unknown" : $"{level >> 12}_{(level >> 8) & 0xF}";

    /// <summary>RRGGBBAA hex strings, each channel within <paramref name="tolerance"/>.</summary>
    private static bool SamePixel(string a, string b, int tolerance)
    {
        a = a.Trim().TrimStart('#'); b = b.Trim().TrimStart('#');
        if (a.Length != 8 || b.Length != 8) return false;
        for (var i = 0; i < 8; i += 2)
        {
            if (!int.TryParse(a.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var x) ||
                !int.TryParse(b.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var y)) return false;
            if (Math.Abs(x - y) > tolerance) return false;
        }
        return true;
    }

    private static IEnumerable<string> Tail(string text, int lines = 6) =>
        text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(lines);
}
