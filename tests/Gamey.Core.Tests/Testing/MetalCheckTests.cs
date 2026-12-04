using Gamey.Core.Bottles;
using Gamey.Core.Testing;
using Gamey.Core.Testing.Checks;
using Xunit;

namespace Gamey.Core.Tests.Testing;

/// <summary>
/// "Does the Metal test really tell?" Every check gets data that should make it pass and data that should make it fail.
/// A test that can only ever pass would prove nothing.
/// </summary>
public class MetalCheckTests
{
    private const string Engine = "/g/engines/cx-wine-26.3-5ead563b";
    private const string Copy = Engine + "+d3dmetal-4.0-beta3";
    private const string D3d11 = "lib/wine/x86_64-windows/d3d11.dll";

    private static readonly Dictionary<string, string> Hashes = new()
    {
        [D3d11] = "aaaa1111aaaa1111",
        ["lib/wine/x86_64-windows/dxgi.dll"] = "bbbb2222bbbb2222",
        ["lib/external/libd3dshared.dylib"] = "cccc3333cccc3333",
    };

    private static ProbeFacts Working() => ProbeFacts.Parse("""
        d3d11.hr=0x00000000
        d3d11.feature_level=0xb100
        adapter.description=AMD Compatibility Mode
        adapter.vendor=0x1002
        adapter.vram_mb=28753
        d3d12.hr=0x00000000
        d3d12.feature_level=0xc100
        d3d12.queue=ok
        d3d12.fence=ok
        render.expected=40 80 BF FF
        render.pixel=4080BFFF
        render.buffer=ok
        render.loop_n=300
        render.loop_ms=412
        draw.status=ok
        draw.pixel=FF0000FF
        draw.expected=FF0000FF
        """.Replace("render.expected=40 80 BF FF", "render.expected=4080BFFF"));

    private static ProbeFacts Failing() => ProbeFacts.Parse("d3d11.hr=0x80004005\nd3d11.feature_level=0x0\n");

    /// <summary>A bottle in which everything is as it should be.</summary>
    internal static CheckContext Good() => new()
    {
        Mac = new MacFacts { Architecture = "arm64", MacOsVersion = "27.2.1", Chip = "Apple M3 Max", HasMetalDevice = true, GpuName = "Apple M3 Max", UnifiedMemory = true, MemoryMb = 36864, RosettaInstalled = true },
        WineProgram = Copy + "/bin/wine",
        BaseWineProgram = Engine + "/bin/wine",
        Environment = new()
        {
            ["CX_GRAPHICS_BACKEND"] = "d3dmetal", ["CX_ACTIVE_GRAPHICS_BACKEND"] = "d3dmetal",
            ["D3DMETAL_FRAMEWORK_PATH"] = Copy + "/lib/external/D3DMetal.framework/D3DMetal",
            ["CX_APPLEGPTK_LIBD3DSHARED_PATH"] = Copy + "/lib/external/libd3dshared.dylib",
            ["DYLD_FALLBACK_LIBRARY_PATH"] = $"{Copy}/lib/external:{Copy}/lib:/usr/lib",
        },
        PathExists = _ => true,
        RuntimeVersion = "4.0-beta3", RuntimeDir = "/g/runtimes/d3dmetal/4.0-beta3", FrameworkVersion = "1.0",
        RecordedHashes = Hashes, ActualHashes = new Dictionary<string, string>(Hashes),
        EngineCopyHashes = Hashes.ToDictionary(h => h.Key, h => (string?)h.Value),
        BaseEngineD3d11Sha = "dddd4444dddd4444",
        Probe = Working(),
        Control = Failing(),
        MappedImages =
        [
            Copy + "/lib/external/D3DMetal.framework/Versions/A/D3DMetal",
            Copy + "/lib/external/libd3dshared.dylib",
            Copy + "/lib/wine/x86_64-windows/d3d11.dll",
            Copy + "/lib/wine/x86_64-windows/dxgi.dll",
            Copy + "/lib/external/D3DMetal.framework/Versions/A/Resources/libmetalirconverter.dylib",
            "/private/var/folders/xx/C/d3dm/metal-probe.exe/shaders.cache/MTLGPUFamilyApple9_0/pipeline_cache.bin",
            "/usr/lib/libSystem.B.dylib",
        ],
        MetalCompiler = new ToolRun(true, 0, "Apple metal version 32023.x"),
        ShaderConverter = new ToolRun(true, 0, "metal-shaderconverter 4.0"),
        GpuCapture = new ToolRun(true, 0, "no processes"),
    };

    private static CheckResult Run(string id, CheckContext c) => MetalChecks.Evaluate(id, c);

    [Fact]
    public void In_a_good_bottle_every_check_passes()
    {
        var c = Good();
        foreach (var id in MetalChecks.KnownIds) Assert.True(Run(id, c).Status == CheckStatus.Pass, $"{id}: {Run(id, c).Summary}");
    }

    [Fact]
    public void Every_check_has_a_title_and_evidence_when_it_passes()
    {
        var c = Good();
        foreach (var id in MetalChecks.KnownIds)
        {
            Assert.NotEqual(id, MetalChecks.TitleOf(id));
            Assert.NotEmpty(Run(id, c).Evidence);
        }
    }

    // ---------------------------------------------------------------- mac_gpu

    [Theory]
    [InlineData("x86_64", "27.2.1", true, true, "Apple silicon")]
    [InlineData("arm64", "14.6", true, true, "older than 15")]
    [InlineData("arm64", "27.2.1", false, true, "no Metal device")]
    [InlineData("arm64", "27.2.1", true, false, "Rosetta")]
    public void The_mac_check_fails_for_each_missing_requirement(string arch, string os, bool metal, bool rosetta, string expected)
    {
        var c = Good();
        c.Mac!.Architecture = arch; c.Mac.MacOsVersion = os; c.Mac.HasMetalDevice = metal; c.Mac.RosettaInstalled = rosetta;
        var r = Run("mac_gpu", c);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Contains(expected, r.Summary);
    }

    [Fact]
    public void Without_facts_about_the_mac_it_is_not_proven_not_passed()
    {
        var c = Good(); c.Mac = null;
        Assert.Equal(CheckStatus.Skipped, Run("mac_gpu", c).Status);
    }

    // ---------------------------------------------------------------- runtime_imported

    [Fact]
    public void An_unimported_runtime_fails_and_says_how_to_get_it()
    {
        var c = Good(); c.RuntimeDir = null; c.RuntimeVersion = null;
        var r = Run("runtime_imported", c);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Contains("gamey runtime get d3dmetal", r.Fix);
    }

    [Fact]
    public void An_import_without_recorded_checksums_cannot_be_called_unchanged()
    {
        var c = Good(); c.RecordedHashes = new Dictionary<string, string>();
        Assert.Equal(CheckStatus.Fail, Run("runtime_imported", c).Status);
    }

    [Fact]
    public void A_changed_missing_or_extra_file_in_the_runtime_is_caught()
    {
        var changed = Good(); changed.ActualHashes = new Dictionary<string, string>(Hashes) { [D3d11] = "ffff" };
        var r = Run("runtime_imported", changed);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Contains(r.Evidence, e => e == $"changed: {D3d11}");

        var gone = Good(); gone.ActualHashes = Hashes.Where(h => h.Key != D3d11).ToDictionary(h => h.Key, h => h.Value);
        Assert.Contains(Run("runtime_imported", gone).Evidence, e => e == $"missing: {D3d11}");

        var extra = Good(); extra.ActualHashes = new Dictionary<string, string>(Hashes) { ["lib/evil.dylib"] = "1" };
        Assert.Contains(Run("runtime_imported", extra).Evidence, e => e == "unexpected: lib/evil.dylib");
    }

    // ---------------------------------------------------------------- engine_has_runtime

    [Fact]
    public void A_bottle_on_the_plain_engine_fails()
    {
        var c = Good(); c.WineProgram = Engine + "/bin/wine";
        var r = Run("engine_has_runtime", c);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Contains("plain engine", r.Summary);
    }

    [Fact]
    public void One_wrong_or_missing_file_in_the_engine_copy_fails()
    {
        var wrong = Good(); wrong.EngineCopyHashes = wrong.EngineCopyHashes!.ToDictionary(h => h.Key, h => h.Key == D3d11 ? "different" : h.Value);
        var r = Run("engine_has_runtime", wrong);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Contains("1 of 3", r.Summary);

        var missing = Good(); missing.EngineCopyHashes = missing.EngineCopyHashes!.ToDictionary(h => h.Key, h => h.Key == D3d11 ? null : h.Value);
        Assert.Equal(CheckStatus.Fail, Run("engine_has_runtime", missing).Status);
    }

    [Fact]
    public void If_the_built_engine_already_has_apples_d3d11_the_overlay_proves_nothing()
    {
        var c = Good(); c.BaseEngineD3d11Sha = Hashes[D3d11];
        var r = Run("engine_has_runtime", c);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Contains("can't show the overlay replaced", r.Summary);
    }

    [Fact]
    public void Uninspected_engine_files_are_not_proven()
    {
        var c = Good(); c.EngineCopyHashes = null;
        Assert.Equal(CheckStatus.Skipped, Run("engine_has_runtime", c).Status);
    }

    // ---------------------------------------------------------------- environment

    [Fact]
    public void A_wrong_backend_unset_or_dangling_path_fails_the_environment_check()
    {
        var backend = Good(); backend.Environment["CX_GRAPHICS_BACKEND"] = "wined3d";
        Assert.Contains("CX_GRAPHICS_BACKEND", Run("environment", backend).Summary);

        var unset = Good(); unset.Environment.Remove("D3DMETAL_FRAMEWORK_PATH");
        Assert.Equal(CheckStatus.Fail, Run("environment", unset).Status);

        var dangling = Good(); dangling.PathExists = p => !p.EndsWith("libd3dshared.dylib");
        Assert.Contains("doesn't exist", Run("environment", dangling).Summary);

        var dyld = Good(); dyld.Environment["DYLD_FALLBACK_LIBRARY_PATH"] = "/usr/lib";
        Assert.Contains("DYLD_FALLBACK_LIBRARY_PATH", Run("environment", dyld).Summary);
    }

    [Fact]
    public void The_overlay_setting_is_only_demanded_when_the_recipe_asked_for_it()
    {
        var c = Good();
        Assert.Equal(CheckStatus.Pass, Run("environment", c).Status);
        c.HudRequested = true;
        Assert.Equal(CheckStatus.Fail, Run("environment", c).Status);
        c.Environment["MTL_HUD_ENABLED"] = "1";
        Assert.Equal(CheckStatus.Pass, Run("environment", c).Status);
    }

    // ---------------------------------------------------------------- inside Wine

    [Fact]
    public void Without_a_running_probe_the_wine_checks_are_not_proven()
    {
        var c = Good(); c.Probe = new ProbeFacts { Ran = false };
        foreach (var id in new[] { "d3d11_device", "d3d12_device", "d3dmetal_in_process", "d3d11_render", "d3d11_draw" })
            Assert.Equal(CheckStatus.Skipped, Run(id, c).Status);
    }

    [Theory]
    [InlineData("d3d11.hr", "0x80004005", "failed")]
    [InlineData("d3d11.feature_level", "0xa100", "feature level")]
    [InlineData("adapter.description", "Microsoft Basic Render Driver", "software")]
    [InlineData("adapter.description", "llvmpipe (LLVM)", "software")]
    public void The_dx11_device_check_fails_for_failure_low_feature_level_or_software(string key, string value, string expected)
    {
        var c = Good(); c.Probe!.Values[key] = value;
        var r = Run("d3d11_device", c);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Contains(expected, r.Summary);
    }

    [Fact]
    public void A_probe_that_says_nothing_about_dx11_is_a_failure_not_a_pass()
    {
        var c = Good(); c.Probe = ProbeFacts.Parse("something unrelated\n");
        Assert.Equal(CheckStatus.Fail, Run("d3d11_device", c).Status);
    }

    [Theory]
    [InlineData("d3d12.hr", "0x887A0004", "failed")]
    [InlineData("d3d12.feature_level", "0xb100", "12_0")]
    [InlineData("d3d12.queue", "failed", "queue")]
    [InlineData("d3d12.fence", "timeout", "fence")]
    public void The_dx12_device_check_fails_for_each_broken_step(string key, string value, string expected)
    {
        var c = Good(); c.Probe!.Values[key] = value;
        var r = Run("d3d12_device", c);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Contains(expected, r.Summary);
    }

    [Fact]
    public void Feature_levels_are_shown_the_way_directx_names_them()
    {
        var r = Run("d3d11_device", Good());
        Assert.Contains("11_1", r.Summary);
        Assert.Contains("12_1", Run("d3d12_device", Good()).Summary);
    }

    // ---------------------------------------------------------------- d3dmetal_in_process

    [Fact]
    public void An_uninspectable_process_is_not_proven_and_says_why()
    {
        var c = Good(); c.MappedImages = null; c.InProcessNote = "lsof isn't allowed to look at the process";
        var r = Run("d3dmetal_in_process", c);
        Assert.Equal(CheckStatus.Skipped, r.Status);
        Assert.Contains("lsof", r.Summary);
    }

    [Theory]
    [InlineData("D3DMetal.framework/Versions/A/D3DMetal", "D3DMetal.framework")]
    [InlineData("libd3dshared.dylib", "libd3dshared.dylib")]
    [InlineData("x86_64-windows/d3d11.dll", "Apple's d3d11.dll")]
    [InlineData("x86_64-windows/dxgi.dll", "Apple's dxgi.dll")]
    public void Each_of_the_four_libraries_must_be_loaded(string drop, string named)
    {
        var c = Good(); c.MappedImages = c.MappedImages!.Where(i => !i.Contains(drop)).ToList();
        var r = Run("d3dmetal_in_process", c);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Contains(named, r.Summary);
    }

    [Fact]
    public void Apples_unix_side_d3d11_so_is_not_demanded_because_the_process_does_not_load_it()
    {
        var c = Good();
        Assert.DoesNotContain(c.MappedImages!, i => i.EndsWith("d3d11.so"));
        Assert.Equal(CheckStatus.Pass, Run("d3dmetal_in_process", c).Status);
    }

    [Fact]
    public void Extra_signs_of_Apples_translation_are_shown_but_not_required()
    {
        var c = Good();
        c.MappedImages = c.MappedImages!.Where(i => !i.Contains("libmetalirconverter") && !i.Contains("shaders.cache")).ToList();
        var r = Run("d3dmetal_in_process", c);
        Assert.Equal(CheckStatus.Pass, r.Status);
        Assert.Contains(r.Evidence, e => e.Contains("shader converter library: not seen"));
        Assert.Contains(Run("d3dmetal_in_process", Good()).Evidence, e => e.Contains("shaders.cache") || e.Contains("/d3dm/"));
    }

    [Fact]
    public void Libraries_loaded_from_somewhere_else_do_not_count()
    {
        var c = Good();
        c.MappedImages = c.MappedImages!.Select(i => i.Replace(Copy, "/Applications/CrossOver.app/lib")).ToList();
        var r = Run("d3dmetal_in_process", c);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Contains("not from the bottle's engine copy", r.Summary);
    }

    // ---------------------------------------------------------------- rendering

    [Fact]
    public void A_wrong_pixel_or_a_corrupted_buffer_fails_the_render_check()
    {
        var pixel = Good(); pixel.Probe!.Values["render.pixel"] = "00000000";
        Assert.Equal(CheckStatus.Fail, Run("d3d11_render", pixel).Status);

        var buffer = Good(); buffer.Probe!.Values["render.buffer"] = "mismatch";
        Assert.Equal(CheckStatus.Fail, Run("d3d11_render", buffer).Status);

        var none = Good(); none.Probe!.Values.Remove("render.pixel");
        Assert.Equal(CheckStatus.Fail, Run("d3d11_render", none).Status);
    }

    [Fact]
    public void One_off_by_one_channel_is_rounding_but_two_is_not()
    {
        var c = Good(); c.Probe!.Values["render.pixel"] = "4180BFFF";
        Assert.Equal(CheckStatus.Pass, Run("d3d11_render", c).Status);
        c.Probe.Values["render.pixel"] = "4280BFFF";
        Assert.Equal(CheckStatus.Fail, Run("d3d11_render", c).Status);
    }

    [Fact]
    public void Speed_is_reported_but_never_judged()
    {
        var c = Good(); c.Probe!.Values["render.loop_ms"] = "999999";
        var r = Run("d3d11_render", c);
        Assert.Equal(CheckStatus.Pass, r.Status);
        Assert.Contains(r.Evidence, e => e.Contains("999999") && e.Contains("information only"));
    }

    [Fact]
    public void A_draw_that_could_not_be_compiled_is_skipped_with_the_reason_never_green()
    {
        var c = Good(); c.Probe!.Values["draw.status"] = "skipped: D3DCompile is not available";
        var r = Run("d3d11_draw", c);
        Assert.Equal(CheckStatus.Skipped, r.Status);
        Assert.Contains("D3DCompile is not available", r.Summary);
    }

    [Fact]
    public void A_wrong_drawn_pixel_fails_the_draw_check()
    {
        var c = Good(); c.Probe!.Values["draw.pixel"] = "00FF00FF";
        Assert.Equal(CheckStatus.Fail, Run("d3d11_draw", c).Status);
    }

    // ---------------------------------------------------------------- the control

    [Fact]
    public void If_plain_wine_also_creates_a_device_the_test_declares_itself_invalid()
    {
        var c = Good(); c.Control = Working();
        var r = Run("stock_wine_fails", c);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.StartsWith("TEST INVALID", r.Summary);
    }

    [Fact]
    public void A_missing_control_leaves_the_test_unproven()
    {
        var c = Good(); c.Control = null;
        Assert.Equal(CheckStatus.Skipped, Run("stock_wine_fails", c).Status);
    }

    // ---------------------------------------------------------------- developer tools

    [Fact]
    public void Missing_tools_fail_with_the_exact_fix_and_broken_ones_say_so()
    {
        var c = Good();
        c.MetalCompiler = new ToolRun(true, 1, "error: cannot execute tool 'metal' due to missing Metal Toolchain");
        var broken = Run("dev_metal_compiler", c);
        Assert.Equal(CheckStatus.Fail, broken.Status);
        Assert.Contains("doesn't work", broken.Summary);
        Assert.Contains("xcodebuild -downloadComponent MetalToolchain", broken.Fix);
        Assert.Contains(broken.Evidence, e => e.Contains("missing Metal Toolchain"));

        c.ShaderConverter = ToolRun.Missing();
        var missing = Run("dev_shader_converter", c);
        Assert.Equal(CheckStatus.Fail, missing.Status);
        Assert.Contains("not installed", missing.Summary);
        Assert.Contains("Metal Shader Converter 4.0 beta 3.pkg", missing.Fix);
    }

    [Fact]
    public void A_tool_that_ran_but_produced_nothing_does_not_pass()
    {
        var c = Good(); c.MetalCompiler = new ToolRun(true, 0, "ok", ProducedOutput: false);
        Assert.Equal(CheckStatus.Fail, Run("dev_metal_compiler", c).Status);
    }

    [Fact]
    public void An_unknown_check_id_is_skipped_not_passed()
    {
        Assert.Equal(CheckStatus.Skipped, Run("nonsense", Good()).Status);
    }
}

public class ProbeFactsTests
{
    [Fact]
    public void Reads_key_value_lines_and_ignores_noise()
    {
        var f = ProbeFacts.Parse("err:vulkan:something went wrong here\nd3d11.hr=0x0\n# comment=1\nadapter.description=AMD Compatibility Mode\n\nsome text with = sign\n");
        Assert.Equal("0x0", f.Get("d3d11.hr"));
        Assert.Equal("AMD Compatibility Mode", f.Get("adapter.description"));
        Assert.Null(f.Get("# comment"));
        Assert.Null(f.Get("some text with "));
    }

    [Fact]
    public void Windows_line_endings_are_fine()
    {
        Assert.Equal("ok", ProbeFacts.Parse("d3d12.queue=ok\r\n").Get("d3d12.queue"));
    }
}
