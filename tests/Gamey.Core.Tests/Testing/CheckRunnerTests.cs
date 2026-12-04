using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Recipes;
using Gamey.Core.Testing;
using Gamey.Core.Testing.Checks;
using Xunit;

namespace Gamey.Core.Tests.Testing;

public class CheckDefinitionTests
{
    private static TestDefinition Metal() => TestDefinition.Load(Path.Combine(TestPaths.RecipesRoot(), "tests", "metal.yml"));

    [Fact]
    public void The_shipped_metal_test_is_valid_and_lists_every_check_once()
    {
        var def = Metal();
        Assert.True(def.IsCheck);
        Assert.Empty(def.Validate());
        Assert.Equal(MetalChecks.KnownIds.OrderBy(x => x), def.Checks.Select(c => c.Id!).OrderBy(x => x));
        Assert.All(def.Checks.Where(c => c.Id!.StartsWith("dev_") || c.Id == "d3d11_draw"), c => Assert.Equal(CheckLevel.Advisory, c.Level));
        Assert.All(def.Checks.Where(c => !c.Id!.StartsWith("dev_") && c.Id != "d3d11_draw"), c => Assert.Equal(CheckLevel.Required, c.Level));
    }

    [Fact]
    public void The_control_is_required_so_a_test_that_cannot_tell_never_reports_usable()
    {
        Assert.Equal(CheckLevel.Required, Metal().Checks.Single(c => c.Id == "stock_wine_fails").Level);
    }

    [Fact]
    public void A_typo_in_a_check_name_is_explained_with_a_suggestion()
    {
        var def = Metal();
        def.Checks[0].Id = "d3d11_devce";
        var e = Assert.Single(def.Validate(), p => p.IsError);
        Assert.Contains("d3d11_devce", e.Message);
        Assert.Contains("d3d11_device", e.Hint);
    }

    [Fact]
    public void Levels_duplicates_missing_checks_and_unknown_types_are_rejected()
    {
        var def = Metal();
        def.Checks[0].Level = "important";
        def.Checks.Add(new CheckSpec { Id = def.Checks[1].Id });
        Assert.Contains(def.Validate(), p => p.Message.Contains("required or advisory"));
        Assert.Contains(def.Validate(), p => p.Message.Contains("listed twice"));

        var none = Metal(); none.Checks.Clear();
        Assert.Contains(none.Validate(), p => p.Message.Contains("needs a list"));

        var odd = Metal(); odd.Type = "benchmark";
        Assert.Contains(odd.Validate(), p => p.Message.Contains("Unknown test type"));
    }

    [Fact]
    public void A_probe_that_points_at_a_file_is_refused_with_a_fix()
    {
        var def = Metal(); def.Program = "probes/nothing.c";
        Assert.Contains(def.Validate(), p => p.Message.Contains("self-contained") && p.Message.Contains("program: |"));
        var d2 = Metal(); d2.Driver = "mac-gpu.swift";
        Assert.Contains(d2.Validate(), p => p.Message.Contains("self-contained") && p.Message.Contains("driver: |"));
    }

    [Fact]
    public void Probe_sources_are_inline_in_the_recipe()
    {
        var def = Metal();
        Assert.Contains("#include", def.Program);
        Assert.Contains("\n", def.Program);
        Assert.Contains("import", def.Driver);
        Assert.DoesNotContain(def.Validate(), p => p.IsError);
    }

    [Fact]
    public void The_probe_build_name_follows_the_text()
    {
        var tools = new Gamey.Core.Testing.ProbeTools(Path.GetTempPath());
        var a = tools.ExePath("t", "int main(){}", ".exe");
        Assert.Equal(a, tools.ExePath("t", "int main(){}", ".exe"));
        Assert.NotEqual(a, tools.ExePath("t", "int main(){return 1;}", ".exe"));
    }

    [Fact]
    public void The_comparison_test_is_still_a_comparison_and_still_valid()
    {
        var mouse = TestDefinition.Load(Path.Combine(TestPaths.RecipesRoot(), "tests", "mouse-input.yml"));
        Assert.False(mouse.IsCheck);
        Assert.Empty(mouse.Validate());
    }

    [Fact]
    public void Opening_the_metal_test_in_the_studio_shows_no_problems_and_hints_typos()
    {
        var root = TestPaths.RecipesRoot();
        var file = Path.Combine(root, "tests", "metal.yml");
        Assert.DoesNotContain(new RecipeResolver(root).Resolve(File.ReadAllText(file), file).Diagnostics, d => d.Severity != Severity.Info);
        var typo = File.ReadAllText(file).Replace("level: required", "levl: required");
        Assert.Contains(new RecipeResolver(root).Resolve(typo, file).Diagnostics, d => d.Message.Contains("levl") && d.Hint!.Contains("level"));
    }
}

public class CheckRunnerTests
{
    private sealed class FakeHost(CheckContext context) : ICheckHost
    {
        public Task<CollectedFacts> CollectAsync(TestDefinition test, string slug, CheckRunOptions options, CancellationToken ct) =>
            Task.FromResult(new CollectedFacts(context, "cx-wine-26.3", "5ead563b00", "d3dmetal 4.0-beta3", "16 files"));
    }

    private static TestDefinition Metal() => TestDefinition.Load(Path.Combine(TestPaths.RecipesRoot(), "tests", "metal.yml"));

    private static async Task<CheckReport> Run(CheckContext c) => await new CheckRunner(new FakeHost(c)).RunAsync(Metal(), "debug-metal");

    /// <summary>A bottle where everything is right, reusing the data of the check tests.</summary>
    private static CheckContext Good()
    {
        return MetalCheckTests.Good();
    }

    [Fact]
    public async Task A_good_bottle_is_usable_and_counts_the_developer_tools()
    {
        var r = await Run(Good());
        Assert.Equal(CheckVerdict.Usable, r.Verdict);
        Assert.Equal("3 of 3 present", r.DeveloperTools);
        Assert.Equal(13, r.Results.Count);
        Assert.All(r.Results, x => Assert.Equal(CheckStatus.Pass, x.Status));
        Assert.Equal("cx-wine-26.3", r.Engine);
    }

    [Fact]
    public async Task Missing_developer_tools_warn_but_do_not_change_the_verdict()
    {
        var c = Good();
        c.MetalCompiler = new ToolRun(true, 1, "missing Metal Toolchain");
        c.ShaderConverter = ToolRun.Missing();
        var r = await Run(c);
        Assert.Equal(CheckVerdict.Usable, r.Verdict);
        Assert.Equal("1 of 3 present", r.DeveloperTools);
        Assert.Equal(CheckStatus.Warn, r.Results.Single(x => x.Id == "dev_metal_compiler").Status);
        Assert.Equal(CheckStatus.Warn, r.Results.Single(x => x.Id == "dev_shader_converter").Status);
    }

    [Fact]
    public async Task One_failed_required_check_makes_the_bottle_not_usable()
    {
        var c = Good();
        c.Probe!.Values["d3d12.fence"] = "timeout";
        var r = await Run(c);
        Assert.Equal(CheckVerdict.NotUsable, r.Verdict);
        Assert.Equal(CheckStatus.Fail, r.Results.Single(x => x.Id == "d3d12_device").Status);
    }

    [Fact]
    public async Task A_required_check_that_could_not_be_measured_means_not_proven_never_usable()
    {
        var c = Good();
        c.MappedImages = null; c.InProcessNote = "lsof isn't allowed to look at the process";
        var r = await Run(c);
        Assert.Equal(CheckVerdict.NotProven, r.Verdict);
        Assert.Equal(CheckStatus.Skipped, r.Results.Single(x => x.Id == "d3dmetal_in_process").Status);
    }

    [Fact]
    public async Task A_control_that_also_works_makes_the_whole_test_invalid()
    {
        var c = Good(); c.Control = c.Probe;
        var r = await Run(c);
        Assert.Equal(CheckVerdict.NotUsable, r.Verdict);
        Assert.StartsWith("TEST INVALID", r.Results.Single(x => x.Id == "stock_wine_fails").Summary);
    }

    [Fact]
    public async Task A_bottle_without_metal_fails_the_checks_that_are_about_metal()
    {
        // what the known-bad run looks like: plain engine, no D3DMetal environment, device creation fails
        var c = Good();
        c.WineProgram = "/g/engines/cx-wine-26.3-5ead563b/bin/wine";
        foreach (var k in new[] { "CX_GRAPHICS_BACKEND", "CX_ACTIVE_GRAPHICS_BACKEND", "D3DMETAL_FRAMEWORK_PATH", "CX_APPLEGPTK_LIBD3DSHARED_PATH" }) c.Environment.Remove(k);
        c.EngineCopyHashes = null;
        c.Probe = ProbeFacts.Parse("d3d11.hr=0x80004005\nd3d12.hr=0x80004005\nd3d12.feature_level=0x0\n");
        c.MappedImages = ["/usr/lib/libSystem.B.dylib"];
        var r = await Run(c);
        Assert.Equal(CheckVerdict.NotUsable, r.Verdict);
        foreach (var id in new[] { "engine_has_runtime", "environment", "d3d11_device", "d3d12_device", "d3dmetal_in_process" })
            Assert.Equal(CheckStatus.Fail, r.Results.Single(x => x.Id == id).Status);
    }

    [Fact]
    public async Task A_check_that_crashes_is_a_failure_not_a_silent_pass()
    {
        var c = Good();
        c.RecordedHashes = null;                // makes runtime_imported take its "no checksums" branch, not crash; so crash another way:
        c.Environment = null!;
        var r = await Run(c);
        Assert.Contains(r.Results, x => x.Status == CheckStatus.Fail && x.Summary.StartsWith("The check itself crashed"));
        Assert.NotEqual(CheckVerdict.Usable, r.Verdict);
    }

    [Fact]
    public async Task The_runner_refuses_a_comparison_test_and_an_invalid_one()
    {
        var mouse = TestDefinition.Load(Path.Combine(TestPaths.RecipesRoot(), "tests", "mouse-input.yml"));
        await Assert.ThrowsAsync<BottleException>(() => new CheckRunner(new FakeHost(Good())).RunAsync(mouse, "x"));
        var bad = Metal(); bad.Checks.Clear();
        await Assert.ThrowsAsync<BottleException>(() => new CheckRunner(new FakeHost(Good())).RunAsync(bad, "x"));
    }

    [Fact]
    public async Task Progress_is_reported_per_check()
    {
        var seen = new List<string>();
        await new CheckRunner(new FakeHost(Good())).RunAsync(Metal(), "b", new CheckRunOptions { Progress = seen.Add });
        Assert.Equal(13, seen.Count);
    }

    [Fact]
    public async Task The_report_round_trips_through_yaml_and_reads_well_as_text_and_markdown()
    {
        var c = Good();
        c.MetalCompiler = new ToolRun(true, 1, "error: cannot execute tool 'metal' due to missing Metal Toolchain");
        var report = await Run(c);
        var back = CheckReport.FromYaml(report.ToYaml());
        Assert.Equal(report.Verdict, back.Verdict);
        Assert.Equal(report.Results.Count, back.Results.Count);
        Assert.Equal(report.Results[3].Evidence, back.Results[3].Evidence);
        Assert.Equal("5ead563b00", back.EngineFingerprint);

        var text = report.ToText();
        Assert.Contains("Result: USABLE", text);
        Assert.Contains("✔ DirectX 11 device through D3DMetal", text);
        Assert.Contains("⚠ Metal shader compiler (Xcode Metal Toolchain) (extra)", text);
        Assert.Contains("→ Install the Metal Toolchain:  xcodebuild -downloadComponent MetalToolchain", text);
        Assert.Contains("missing Metal Toolchain", text);

        var md = report.ToMarkdown();
        Assert.Contains("**Result: USABLE**", md);
        Assert.Contains("| ✔ | DirectX 11 device through D3DMetal |", md);
        Assert.Contains("**Fix:**", md);
    }

    [Fact]
    public void The_verdict_rules_in_one_place()
    {
        CheckResult R(string level, string status) => new() { Level = level, Status = status };
        Assert.Equal(CheckVerdict.Usable, CheckReport.VerdictFor([R("required", "pass"), R("advisory", "warn")]));
        Assert.Equal(CheckVerdict.NotUsable, CheckReport.VerdictFor([R("required", "pass"), R("required", "fail")]));
        Assert.Equal(CheckVerdict.NotProven, CheckReport.VerdictFor([R("required", "pass"), R("required", "skipped")]));
        Assert.Equal(CheckVerdict.NotUsable, CheckReport.VerdictFor([R("required", "skipped"), R("required", "fail")]));
        Assert.Equal(CheckVerdict.NotProven, CheckReport.VerdictFor([]));
        Assert.Equal(CheckVerdict.NotProven, CheckReport.VerdictFor([R("advisory", "pass")]));   // nothing required was checked
    }
}

public class RuntimeManifestTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-manifest").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private void F(string rel, string text) { var p = Path.Combine(_dir, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }

    [Fact]
    public void Every_regular_file_is_hashed_except_the_runtime_file_and_symlinks_are_skipped()
    {
        F("lib/a.dll", "a"); F("lib/sub/b.so", "b"); F("runtime.yml", "name: x");
        File.CreateSymbolicLink(Path.Combine(_dir, "lib/link"), "a.dll");
        var m = RuntimeManifest.Compute(_dir);
        Assert.Equal(["lib/a.dll", "lib/sub/b.so"], m.Keys);
        Assert.Equal(RuntimeManifest.Hash(Path.Combine(_dir, "lib/a.dll")), m["lib/a.dll"]);
    }

    [Fact]
    public void What_is_written_at_import_reads_back_and_a_change_is_visible()
    {
        F("lib/a.dll", "a");
        var m = RuntimeManifest.Compute(_dir);
        File.WriteAllText(Path.Combine(_dir, "runtime.yml"), "name: x\nfiles:\n  - lib/a.dll\n" + RuntimeManifest.ToYaml(m));
        Assert.Equal(m, RuntimeManifest.Recorded(_dir));
        F("lib/a.dll", "tampered");
        Assert.NotEqual(RuntimeManifest.Recorded(_dir)["lib/a.dll"], RuntimeManifest.Compute(_dir)["lib/a.dll"]);
    }

    [Fact]
    public void An_import_without_hashes_reads_as_empty()
    {
        File.WriteAllText(Path.Combine(_dir, "runtime.yml"), "name: x\nversion: \"1\"\n");
        Assert.Empty(RuntimeManifest.Recorded(_dir));
        Assert.Empty(RuntimeManifest.Recorded(Path.Combine(_dir, "nothing")));
    }
}

public class DebugMetalRecipeTests
{
    [Fact]
    public void The_debug_metal_bottle_uses_metal_and_the_same_engine_as_the_games()
    {
        var root = TestPaths.RecipesRoot();
        ResolveResult Resolve(string name)
        {
            var file = Path.Combine(root, name + ".yml");
            var r = new RecipeResolver(root).Resolve(File.ReadAllText(file), file);
            Assert.DoesNotContain(r.Diagnostics, d => d.Severity == Severity.Error);
            return r;
        }
        var debug = Resolve("debug-metal");
        Assert.Equal(Resolve("overwatch-battlenet").EngineFingerprint, debug.EngineFingerprint);
        Assert.Equal("d3dmetal", Assert.Single(debug.Runtimes).Name);
        Assert.Equal("d3dmetal", debug.Get("environment.CX_GRAPHICS_BACKEND"));
        Assert.Contains(debug.Features, f => f.Name == "metal" && f.Options.Contains("hud"));
    }
}

public class FeatureTestLinkTests : Bottles.BottleTestBase
{
    private ResolveResult Resolve(string featureYaml)
    {
        File.WriteAllText(Path.Combine(Recipes, "features", "probe-me.yml"), featureYaml);
        var file = WriteRecipe("linked", "name: Linked\nkind: recipe\nuses:\n  - feature: probe-me\n");
        return new RecipeResolver(Recipes).Resolve(File.ReadAllText(file), file);
    }

    [Fact]
    public void The_metal_feature_says_which_test_proves_it_and_the_bottle_remembers_it()
    {
        var file = Path.Combine(Recipes, "debug-metal.yml");
        var r = new RecipeResolver(Recipes).Resolve(File.ReadAllText(file), file);
        Assert.Equal("metal", Assert.Single(r.Tests));
        Assert.Equal(["metal"], BottleSettings.From(r).Tests);
        Assert.Contains(r.Files, f => f.EndsWith("tests/metal.yml"));
    }

    [Fact]
    public void A_feature_pointing_at_a_missing_test_gets_a_hint()
    {
        var r = Resolve("name: P\nkind: feature\ntests:\n  - metl\n");
        var d = Assert.Single(r.Diagnostics, x => x.Message.Contains("metl"));
        Assert.Contains("Did you mean 'metal'?", d.Hint);
        Assert.Empty(r.Tests);
    }

    [Fact]
    public void A_feature_cannot_name_a_comparison_test()
    {
        var r = Resolve("name: P\nkind: feature\ntests:\n  - mouse-input\n");
        Assert.Contains(r.Diagnostics, x => x.Message.Contains("comparison test"));
        Assert.Empty(r.Tests);
    }

    [Fact]
    public void The_same_test_named_twice_is_listed_once()
    {
        var r = Resolve("name: P\nkind: feature\ntests: [metal, metal]\n");
        Assert.Equal("metal", Assert.Single(r.Tests));
    }

    [Fact]
    public void Tests_must_be_a_list()
    {
        var r = Resolve("name: P\nkind: feature\ntests: metal\n");
        Assert.Contains(r.Diagnostics, x => x.Severity == Severity.Error && x.Message.Contains("must be a list"));
    }

    [Fact]
    public async Task A_new_bottle_remembers_its_tests_on_disk()
    {
        var b = await Service().CreateAsync("dm", "debug-metal");
        Assert.Equal(["metal"], Service().Get(b.Slug).Config.Settings.Tests);
    }
}
