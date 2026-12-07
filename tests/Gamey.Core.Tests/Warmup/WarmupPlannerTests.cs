using Gamey.Core.Warmup;
using Xunit;

namespace Gamey.Core.Tests.Warmup;

public class WarmupPlannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gamey-warmup-" + Guid.NewGuid().ToString("N"));
    public WarmupPlannerTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* the temp folder is cleaned later */ } }

    private static readonly (string, uint, byte)[] Mesh = [("POSITION", 0, 7), ("TEXCOORD", 0, 3)];
    private static readonly (string, uint, byte)[] Skinned = [("POSITION", 0, 7), ("TEXCOORD", 0, 3), ("BLENDWEIGHT", 0, 15)];

    /// <summary>Writes one program the way an extractor does: shader folder, two stages, metadata for each.</summary>
    private string Program(string shader, int pass, string passName, int blob, byte[] vs, byte[] ps, string keyword = "")
    {
        var dir = Path.Combine(_root, "assets", shader + ".shader.bytecode");
        Directory.CreateDirectory(dir);
        var n = Directory.GetFiles(dir, "*.dxbc").Length;
        foreach (var code in new[] { vs, ps })
        {
            var f = Path.Combine(dir, $"{n++:0000}_endfield_dxbc_{n}.dxbc");
            File.WriteAllBytes(f, code);
            // the real metadata names "vertex" for both entries of a program: the planner must not trust it
            File.WriteAllText(f + ".metadata.json", $"{{\"SourceSubShaderIndex\":0,\"SourcePassIndex\":{pass},\"SourcePassName\":\"{passName}\",\"SourceProgramBlobIndex\":{blob},\"SourceSubProgramIndex\":0,\"SourceSerializedProgramStage\":\"vertex\",\"SourceCompiledKeywords\":[{(keyword == "" ? "" : "\"" + keyword + "\"")}],\"SourceLocalKeywords\":[]}}");
        }
        return dir;
    }

    private AssetCatalog Scan() { var c = new AssetCatalog(); c.Scan(Path.Combine(_root, "assets")); return c; }

    /// <summary>One stage as its own program (Unity 2022 player sub-programs, Petit Planet): its own blob index and keywords.</summary>
    private void Stage(string shader, int pass, int blob, byte[] code, params string[] keywords)
    {
        var dir = Path.Combine(_root, "assets", shader + ".shader.bytecode");
        Directory.CreateDirectory(dir);
        var f = Path.Combine(dir, $"{blob:0000}_d3d_program.dxbc");
        File.WriteAllBytes(f, code);
        var kw = string.Join(',', keywords.Select(k => "\"" + k + "\""));
        File.WriteAllText(f + ".metadata.json", $"{{\"SourceSubShaderIndex\":0,\"SourcePassIndex\":{pass},\"SourcePassName\":\"P{pass}\",\"SourceProgramBlobIndex\":{blob},\"SourceSubProgramIndex\":{blob},\"SourceCompiledKeywords\":[{kw}],\"SourceLocalKeywords\":[]}}");
    }

    [Fact]
    public void Separate_stage_programs_are_paired_per_pass_by_their_keywords()
    {
        // Petit Planet's ProxyUber: the vertex stage strips the keywords only the pixel stage uses.
        var vPlain = TestDxbc.Vertex(Mesh);
        var vArray = TestDxbc.Vertex(Skinned);
        Stage("Uber", 0, 1, vPlain);
        Stage("Uber", 0, 2, vArray, "_USE_TEXTURE_ARRAY");
        Stage("Uber", 0, 3, TestDxbc.Pixel(1));
        Stage("Uber", 0, 4, TestDxbc.Pixel(2), "_USE_TEXTURE_ARRAY");
        Stage("Uber", 0, 5, TestDxbc.Pixel(3), "_USE_EMISSION", "_USE_TEXTURE_ARRAY");
        Stage("Uber", 0, 6, TestDxbc.Pixel(4), "_HLOD_FADE_ON");
        Stage("Uber", 1, 7, TestDxbc.Pixel(5));                         // another pass: never paired with pass 0's vertex stages

        var c = Scan();
        string H(byte[] b) => Dxbc.HashText(b);
        var pairs = c.Pairs.Select(p => (p.Vs, p.Ps)).ToHashSet();
        Assert.Equal(4, pairs.Count);
        Assert.Contains((H(vPlain), H(TestDxbc.Pixel(1))), pairs);
        Assert.Contains((H(vArray), H(TestDxbc.Pixel(2))), pairs);
        Assert.Contains((H(vArray), H(TestDxbc.Pixel(3))), pairs);       // largest vertex keyword set inside the pixel one
        Assert.Contains((H(vPlain), H(TestDxbc.Pixel(4))), pairs);       // a pixel-only keyword: the plain vertex stage
        Assert.DoesNotContain(c.Pairs, p => p.Ps == H(TestDxbc.Pixel(5)));
    }

    [Fact]
    public void Stage_is_read_from_the_bytecode_and_the_hash_matches_the_shim()
    {
        Assert.Equal(DxbcStage.Vertex, Dxbc.StageOf(TestDxbc.Vertex(Mesh)));
        Assert.Equal(DxbcStage.Fragment, Dxbc.StageOf(TestDxbc.Pixel()));
        Assert.Equal(DxbcStage.Compute, Dxbc.StageOf(TestDxbc.Build(5)));
        Assert.Equal(DxbcStage.Unknown, Dxbc.StageOf([1, 2, 3]));
        // The shim's FNV-1a 64 starts from 1469598103934665603 (not the textbook offset basis); the planner must name shaders the same way.
        Assert.Equal(4953267810257967366UL, Dxbc.Hash("a"u8));
        Assert.NotEqual(0UL, Dxbc.Hash([]));
    }

    [Fact]
    public void Input_signature_ignores_order_and_names_semantic_index_and_component_count()
    {
        var a = Dxbc.InputSignature(TestDxbc.Vertex(("TEXCOORD", 0, 3), ("POSITION", 0, 7)));
        var b = Dxbc.InputSignature(TestDxbc.Vertex(("POSITION", 0, 7), ("TEXCOORD", 0, 3)));
        Assert.Equal(a, b);
        Assert.Equal("POSITION 0:3|TEXCOORD 0:2", a);
        Assert.Equal("", Dxbc.InputSignature(TestDxbc.Pixel()));
    }

    [Fact]
    public void Pairs_are_found_per_program_even_though_the_metadata_says_vertex_twice()
    {
        Program("Lit", 0, "ForwardLit", 1, TestDxbc.Vertex(Mesh), TestDxbc.Pixel(1));
        Program("Lit", 0, "ForwardLit", 2, TestDxbc.Vertex(Mesh), TestDxbc.Pixel(2), "FOG");
        Program("Water", 1, "Refraction", 1, TestDxbc.Vertex(Skinned), TestDxbc.Pixel(3));
        var c = Scan();
        Assert.Equal(3, c.Variants);
        Assert.Equal(3, c.Pairs.Count);
        Assert.Equal(new[] { "ForwardLit", "ForwardLit", "Refraction" }, c.Pairs.Select(p => p.Pass).Order().ToArray());
    }

    private static string Key(string vs, string ps, string formats, string layout) => string.Join('\t', vs, ps, formats, "-", layout, "1.0");

    private ProfileStore Learn(params string[] lines)
    {
        var rec = Path.Combine(_root, "record"); Directory.CreateDirectory(rec);
        File.WriteAllLines(Path.Combine(rec, "keys-1.tsv"), lines);
        return ProfileStore.Load(rec);
    }

    [Fact]
    public void Common_tier_spreads_what_play_taught_over_the_pairs_not_played()
    {
        Program("Lit", 0, "ForwardLit", 1, TestDxbc.Vertex(Mesh), TestDxbc.Pixel(1));
        Program("Lit", 0, "ForwardLit", 2, TestDxbc.Vertex(Mesh), TestDxbc.Pixel(2));          // never played, same pass and same inputs
        Program("Water", 1, "Refraction", 1, TestDxbc.Vertex(Skinned), TestDxbc.Pixel(3));     // nothing learned for this pass
        var c = Scan();
        var played = c.Pairs.First(p => p.Pass == "ForwardLit");
        var profile = Learn(Key(played.Vs, played.Ps, "28,0,0,0,0,0,0,0,40", "POSITION:0:6:0:0:0:0"));
        var plan = WarmupPlanner.Build(c, profile, Path.Combine(_root, "record"), Path.Combine(_root, "plan"));

        Assert.Equal(1, plan.Learned);
        Assert.Equal(1, plan.Common);                     // the second ForwardLit pair; the played one is not repeated
        Assert.Equal(2, plan.Pipelines);
        Assert.Equal(1, plan.PairsWithoutStates);         // Refraction
        var lines = File.ReadAllLines(Path.Combine(_root, "plan", WarmupPlanner.PlanFile));
        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => Assert.Equal("28,0,0,0,0,0,0,0,40", l.Split('\t')[2]));
        Assert.Equal(plan.Shaders, Directory.GetFiles(Path.Combine(_root, "plan"), "*.dxbc").Length);
        Assert.Equal(0, plan.MissingShaders);
    }

    [Fact]
    public void Most_used_state_comes_first_and_layouts_per_signature_are_limited()
    {
        Program("Lit", 0, "ForwardLit", 1, TestDxbc.Vertex(Mesh), TestDxbc.Pixel(1));
        Program("Lit", 0, "ForwardLit", 2, TestDxbc.Vertex(Mesh), TestDxbc.Pixel(2));
        var c = Scan();
        var played = c.Pairs.First();
        var rec = Path.Combine(_root, "record"); Directory.CreateDirectory(rec);
        File.WriteAllLines(Path.Combine(rec, "keys-1.tsv"), [Key(played.Vs, played.Ps, "28,0,0,0,0,0,0,0,0", "A"), Key(played.Vs, played.Ps, "10,0,0,0,0,0,0,0,0", "B")]);
        File.WriteAllLines(Path.Combine(rec, "keys-2.tsv"), [Key(played.Vs, played.Ps, "10,0,0,0,0,0,0,0,0", "B")]);   // second session: B and its format are used twice
        var profile = ProfileStore.Load(rec);
        Assert.Equal("B", profile.LayoutsBySignature(c.SignatureOf)[c.SignatureOf(played.Vs)!][0]);
        Assert.Equal("10,0,0,0,0,0,0,0,0", profile.StatesByPass(c.PassOf)["ForwardLit"][0].Formats);

        var one = WarmupPlanner.Build(c, profile, rec, Path.Combine(_root, "p1"), new PlanOptions { Tiers = ["common"] });
        var two = WarmupPlanner.Build(c, profile, rec, Path.Combine(_root, "p2"), new PlanOptions { Tiers = ["common"], LayoutsPerSignature = 2 });
        Assert.Equal(2 * 2, one.Common);                  // 2 pairs × 2 states × 1 layout
        Assert.Equal(2 * 2 * 2, two.Common);
    }

    [Fact]
    public void Old_recordings_without_a_depth_format_still_load()
    {
        var k = PipelineKey.Parse(Key("0123456789abcdef", "fedcba9876543210", "28,0,0,0,0,0,0,0", "-"));
        Assert.Equal("28,0,0,0,0,0,0,0,0", k!.Formats);
        Assert.Null(PipelineKey.Parse("garbage"));
    }

    [Fact]
    public void A_plan_without_a_profile_is_empty_but_not_an_error()
    {
        Program("Lit", 0, "ForwardLit", 1, TestDxbc.Vertex(Mesh), TestDxbc.Pixel(1));
        var plan = WarmupPlanner.Build(Scan(), ProfileStore.Load(Path.Combine(_root, "none")), Path.Combine(_root, "none"), Path.Combine(_root, "plan"));
        Assert.Equal(0, plan.Pipelines);
        Assert.Equal(1, plan.PairsWithoutStates);
        Assert.Empty(File.ReadAllLines(Path.Combine(_root, "plan", WarmupPlanner.PlanFile)));
    }
}
