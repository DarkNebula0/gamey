using Gamey.Core.Diagnostics;
using Gamey.Core.Recipes;
using Gamey.Core.Util;
using Xunit;

namespace Gamey.Core.Tests.Testing;

/// <summary>
/// The D3DMetal pipeline shim (feature d3dmetal-pso-fix). Its analysis code is taken straight out of the shipped
/// feature file and built for this Mac with a test main, without the hook (GAMEY_PSO_NO_HOOK), then fed synthetic
/// pipelines and shader containers.
/// </summary>
public class PsoShimTests
{
    private const string Harness = """

        // ── test main ──
        static uint32_t g_comp = 3;                                    // component type the test shader's outputs have: 1 uint, 2 sint, 3 float
        static size_t dxbc(uint8_t *b, int with_target1)
        {
            int n = with_target1 ? 2 : 1;
            uint32_t osg_data = 8 + n * 32 + 10;                       // header, elements, "SV_Target\0"
            uint32_t off_hash = 32 + 2 * 4, off_osg = off_hash + 8 + 20, total = off_osg + 8 + osg_data;
            memset(b, 0, total);
            memcpy(b, "DXBC", 4); for (int i = 0; i < 16; i++) b[4 + i] = (uint8_t)(i + 1);
            uint32_t v = 1, count = 2; memcpy(b + 20, &v, 4); memcpy(b + 24, &total, 4); memcpy(b + 28, &count, 4);
            memcpy(b + 32, &off_hash, 4); memcpy(b + 36, &off_osg, 4);
            memcpy(b + off_hash, "HASH", 4); uint32_t hs = 20; memcpy(b + off_hash + 4, &hs, 4); memset(b + off_hash + 12, 0xAB, 16);
            memcpy(b + off_osg, "OSG1", 4); memcpy(b + off_osg + 4, &osg_data, 4);
            uint8_t *d = b + off_osg + 8; uint32_t nn = n, eight = 8, name = 8 + n * 32; memcpy(d, &nn, 4); memcpy(d + 4, &eight, 4);
            for (uint32_t e = 0; e < (uint32_t)n; e++)
            {
                uint8_t *el = d + 8 + e * 32; uint32_t sysv = 64, comp = g_comp;
                memcpy(el + 4, &name, 4); memcpy(el + 8, &e, 4); memcpy(el + 12, &sysv, 4); memcpy(el + 16, &comp, 4); memcpy(el + 20, &e, 4); el[24] = 0xf;
            }
            memcpy(d + name, "SV_Target", 10);
            return total;
        }

        static int run_graphics(int enable, int src, int dst, int target1)
        {
            static uint8_t code[512]; GraphicsDesc g; memset(&g, 0, sizeof g);
            g.ps.code = code; g.ps.length = dxbc(code, target1);
            g.blend.rt[0].blend_enable = enable; g.blend.rt[0].src = src; g.blend.rt[0].dst = dst;
            g.blend.rt[0].src_alpha = 2; g.blend.rt[0].dst_alpha = 1; g.num_render_targets = 1; g.rtv_formats[0] = 28;
            PipelineView v; view_from_graphics(&g, &v); ShaderInfo s; shader_info(v.ps, &s); int rt = -1;
            return classify(&v, &s, &rt);
        }

        int main(void)
        {
            printf("graphics a=%c b=%c d=%c none=%d\n",
                run_graphics(0, BLEND_SRC1_COLOR, BLEND_INV_SRC1_COLOR, 0),
                run_graphics(1, 5, BLEND_INV_SRC1_ALPHA, 0),
                run_graphics(1, BLEND_SRC1_COLOR, BLEND_INV_SRC1_COLOR, 1),
                run_graphics(1, 5, 6, 0));

            static uint8_t code[512]; ShaderBytecode ps = { code, dxbc(code, 0) };
            ShaderInfo si; shader_info(&ps, &si);
            printf("shader known=%d target1=%d max=%d hash=%02x\n", si.known, si.has_target1, si.max_target, si.hash[0]);

            // stream: PS, blend (case a), render target formats
            _Alignas(8) uint8_t stream[24 + 336 + 40]; memset(stream, 0, sizeof stream);
            uint32_t t = 2; memcpy(stream, &t, 4); memcpy(stream + 8, &ps, sizeof ps);
            t = 8; memcpy(stream + 24, &t, 4);
            BlendDesc bd; memset(&bd, 0, sizeof bd); bd.rt[0].src = BLEND_SRC1_ALPHA; bd.rt[0].dst = 1; memcpy(stream + 28, &bd, sizeof bd);
            t = 15; memcpy(stream + 360, &t, 4); int32_t fmt = 28; uint32_t nrt = 1; memcpy(stream + 364, &fmt, 4); memcpy(stream + 396, &nrt, 4);
            StreamDesc sd = { sizeof stream, stream }; PipelineView v; BlendDesc def; int rt = -1;
            int ok = view_from_stream(&sd, &v, &def); shader_info(v.ps, &si);
            printf("stream ok=%d case=%c rts=%u fmt=%d\n", ok, classify(&v, &si, &rt), v.num_rt, v.rtv_formats ? v.rtv_formats[0] : -1);

            // a stream without a blend subobject uses D3D12's default blend: no SRC1, case none
            StreamDesc only_ps = { 24, stream }; ok = view_from_stream(&only_ps, &v, &def);
            printf("default ok=%d case=%d\n", ok, classify(&v, &si, &rt));

            // an unknown subobject type: nothing is trusted
            uint8_t bad[16] = { 99 }; StreamDesc sb = { sizeof bad, bad };
            printf("unknown ok=%d\n", view_from_stream(&sb, &v, &def));

            // ── fix: the two blend states Overwatch's failing pipelines use (independent blend, RT0) ──
            static uint8_t nocode[512]; GraphicsDesc g; memset(&g, 0, sizeof g);
            g.ps.code = nocode; g.ps.length = dxbc(nocode, 0); g.num_render_targets = 1; g.blend.independent = 1;
            RtBlend s1 = { 1, 0, 2, BLEND_SRC1_COLOR, 1, 1, BLEND_SRC1_ALPHA, 1, 4, 0xf };   // fmt 10: Src + Dst*SRC1
            RtBlend s2 = { 1, 0, 1, BLEND_SRC1_COLOR, 1, 5, 6, 1, 4, 0x7 };                  // fmt 26: Dst*SRC1
            for (int as_one = 1; as_one >= 0; as_one--)
            {
                GraphicsDesc copy; g.blend.rt[0] = s1;
                int f1 = repaired_graphics(&g, &copy, as_one); RtBlend r1 = copy.blend.rt[0];
                int untouched = memcmp(&g.blend.rt[0], &s1, sizeof s1) == 0;
                g.blend.rt[0] = s2;
                int f2 = repaired_graphics(&g, &copy, as_one); RtBlend r2 = copy.blend.rt[0];
                printf("fix as_one=%d s1=%d:%d/%d/%d/%d s2=%d:%d/%d/%d/%d game_untouched=%d\n", as_one,
                    f1, r1.src, r1.dst, r1.src_alpha, r1.dst_alpha, f2, r2.src, r2.dst, r2.src_alpha, r2.dst_alpha, untouched);
            }
            // real dual-source (shader writes SV_Target1) and plain pipelines are left alone
            static uint8_t dualcode[512]; GraphicsDesc dual = g; dual.ps.code = dualcode; dual.ps.length = dxbc(dualcode, 1); dual.blend.rt[0] = s1;
            GraphicsDesc copy; GraphicsDesc plain = g; plain.blend.rt[0].dst = 6; plain.blend.rt[0].dst_alpha = 6;
            printf("leave dual=%d plain=%d\n", repaired_graphics(&dual, &copy, 1), repaired_graphics(&plain, &copy, 1));

            // stream (case a from above): the copy is repaired, the game's stream bytes stay as they were
            uint8_t saved[sizeof stream]; memcpy(saved, stream, sizeof stream);
            StreamDesc fixed_sd; uint8_t *buf = repaired_stream(&sd, &fixed_sd, 1);
            BlendDesc fb; if (buf) memcpy(&fb, buf + 28, sizeof fb);
            printf("stream fixed=%d src=%d dst=%d game_untouched=%d none=%s\n", buf != NULL, buf ? fb.rt[0].src : -1, buf ? fb.rt[0].dst : -1,
                memcmp(saved, stream, sizeof stream) == 0, repaired_stream(&only_ps, &fixed_sd, 1) == NULL ? "left" : "changed");
            free(buf);

            // ── capabilities: what changes with each switch, and nothing else ──
            CapsSwitches off = { 0, 0, 0 }, nofp16 = { 1, 0, 0 }, w32 = { 0, 1, 0 }, sm65 = { 0, 0, 1 };
            char dsc[256], chg[160];
            uint32_t opt[10] = { 1, 1, 0x3, 2, 3 };            // MinPrecisionSupport = 10-bit | 16-bit
            int c_opt = caps_apply(0, opt, sizeof opt, &nofp16, dsc, sizeof dsc, chg, sizeof chg);
            uint32_t opt_b[10] = { 1, 1, 0x3, 2, 3 };
            int c_nosw = caps_apply(0, opt_b, sizeof opt_b, &off, dsc, sizeof dsc, chg, sizeof chg);
            uint32_t o1[6] = { 1, 32, 64, 4096, 1, 1 };
            int c_o1 = caps_apply(8, o1, sizeof o1, &w32, dsc, sizeof dsc, chg, sizeof chg);
            uint32_t smv = 0x66, smlow = 0x60;
            int c_sm = caps_apply(7, &smv, 4, &sm65, dsc, sizeof dsc, chg, sizeof chg);
            int c_smlow = caps_apply(7, &smlow, 4, &sm65, dsc, sizeof dsc, chg, sizeof chg);
            uint32_t o4[3] = { 1, 2, 1 };
            int c_o4 = caps_apply(23, o4, sizeof o4, &nofp16, dsc, sizeof dsc, chg, sizeof chg);
            uint32_t fsup[4] = { 28, 0xffff, 0xffff, 0 };
            CapsSwitches all = { 1, 1, 1 };
            int c_other = caps_apply(3, fsup, sizeof fsup, &all, dsc, sizeof dsc, chg, sizeof chg);
            printf("caps opt=%d:%x,%u,%u nosw=%d:%x o1=%d:%u/%u/%u sm=%d:%x low=%d:%x o4=%d:%u,%u other=%d:%u\n",
                c_opt, opt[2], opt[0], opt[3], c_nosw, opt_b[2], c_o1, o1[1], o1[2], o1[3], c_sm, smv, c_smlow, smlow, c_o4, o4[2], o4[1], c_other, fsup[1]);

            // ── compute shader facts from a DXBC container ──
            static uint8_t cs[1024]; memset(cs, 0, sizeof cs);
            uint32_t dxil[2] = { (5u << 16) | 0x66, 0 };                     // cs_6_6
            uint64_t sfi = 0x4000 | 0x40000;                                  // waveops, native16
            uint32_t psv[13] = { 48 }; psv[1 + 4] = 64; psv[1 + 5] = 64; psv[1 + 9] = 256; psv[1 + 10] = 1; psv[1 + 11] = 1;
            const char rdat[] = "....rw_spd_global_atomic....";
            const void *cd[4] = { dxil, &sfi, psv, rdat }; uint32_t cz[4] = { 8, 8, 52, sizeof rdat }; const char *cc[4] = { "DXIL", "SFI0", "PSV0", "RDAT" };
            uint32_t off_c = 32 + 4 * 4; memcpy(cs, "DXBC", 4); uint32_t four = 4; memcpy(cs + 28, &four, 4);
            for (int i = 0; i < 4; i++) { memcpy(cs + 32 + i * 4, &off_c, 4); memcpy(cs + off_c, cc[i], 4); memcpy(cs + off_c + 4, &cz[i], 4); memcpy(cs + off_c + 8, cd[i], cz[i]); off_c += 8 + cz[i]; }
            ShaderBytecode csbc = { cs, off_c }; ComputeInfo ci; compute_info(&csbc, &ci); char fl[160]; sfi0_names(ci.sfi0, fl, sizeof fl);
            printf("cs sm=%d.%d threads=%ux%ux%u wave=%u..%u flags=%s keys=%s\n", ci.sm_major, ci.sm_minor, ci.threads[0], ci.threads[1], ci.threads[2], ci.wave_min, ci.wave_max, fl, ci.keys);

            // a stream with a compute shader (subobject type 6) is recognised
            _Alignas(8) uint8_t cstream[24]; memset(cstream, 0, sizeof cstream); uint32_t t6 = 6; memcpy(cstream, &t6, 4); memcpy(cstream + 8, &csbc, sizeof csbc);
            StreamDesc csd = { sizeof cstream, cstream }; ok = view_from_stream(&csd, &v, &def);
            printf("stream-cs ok=%d cs=%d ps=%d\n", ok, v.cs != NULL && v.cs->length == csbc.length, v.ps != NULL);

            // ── timestamps: scheduler ──
            uint64_t st[3];
            uint64_t end1 = ts_assign(1000, 0, 400, 3, st);              // GPU free: starts now
            printf("ts1 %llu %llu %llu end=%llu\n", (unsigned long long)st[0], (unsigned long long)st[1], (unsigned long long)st[2], (unsigned long long)end1);
            uint64_t end2 = ts_assign(1100, end1, 200, 1, st);           // GPU still busy: starts at the predicted end
            printf("ts2 %llu end=%llu\n", (unsigned long long)st[0], (unsigned long long)end2);
            printf("busy %llu %llu %llu\n", (unsigned long long)gpu_busy(100, 50, 300), (unsigned long long)gpu_busy(100, 250, 300), (unsigned long long)gpu_busy(100, 400, 300));
            Ema e = { 0, 0 }; ema_add(&e, 10e6); double first = e.ns; ema_add(&e, 20e6);
            printf("ema %.0f %.0f qpc %llu freq %llu\n", first, e.ns, (unsigned long long)ns_to_qpc(123456789ull), (unsigned long long)TS_FREQUENCY);

            // ── integer render targets: a shader that writes uint into an _SINT target gets the _UINT format in the copy ──
            int_targets = 1; g_comp = 1;
            static uint8_t ic[512]; GraphicsDesc ig; memset(&ig, 0, sizeof ig);
            ig.ps.code = ic; ig.ps.length = dxbc(ic, 0); ig.num_render_targets = 1; ig.rtv_formats[0] = 14;   // R16G16B16A16_SINT
            GraphicsDesc icopy; int i1 = repaired_graphics(&ig, &icopy, 1); int32_t i1f = icopy.rtv_formats[0]; int i1game = ig.rtv_formats[0];
            ig.rtv_formats[0] = 12; int i2 = repaired_graphics(&ig, &icopy, 1);                              // already UINT: left alone
            g_comp = 2; dxbc(ic, 0); ig.rtv_formats[0] = 12; int i3 = repaired_graphics(&ig, &icopy, 1); int32_t i3f = icopy.rtv_formats[0];   // int shader, UINT target
            g_comp = 3; dxbc(ic, 0); ig.rtv_formats[0] = 14; int i4 = repaired_graphics(&ig, &icopy, 1);   // float shader: left alone
            g_comp = 1; ShaderBytecode ips = { ic, dxbc(ic, 0) };
            _Alignas(8) uint8_t is[24 + 40]; memset(is, 0, sizeof is);
            uint32_t it = 2; memcpy(is, &it, 4); memcpy(is + 8, &ips, sizeof ips);
            it = 15; memcpy(is + 24, &it, 4); int32_t ifmt = 14; uint32_t inrt = 1; memcpy(is + 28, &ifmt, 4); memcpy(is + 60, &inrt, 4);
            StreamDesc isd = { sizeof is, is }; StreamDesc iout; uint8_t *ibuf = repaired_stream(&isd, &iout, 1);
            int32_t isf = 0; if (ibuf) memcpy(&isf, ibuf + 28, 4);
            int32_t still; memcpy(&still, is + 28, 4);
            uint32_t o5[3] = { 0, 2, 11 }; char d5[256], c5[160];
            int ch5 = caps_apply(27, o5, sizeof o5, &all, d5, sizeof d5, c5, sizeof c5);
            printf("opts5 changed=%d desc=%s\n", ch5, d5);
            printf("int-targets sint=%d:%d game=%d uint=%d int-shader=%d:%d float=%d stream=%d:%d game_untouched=%d\n", i1, i1f, i1game, i2, i3, i3f, i4, ibuf != NULL, isf, still == 14);
            free(ibuf);
            return 0;
        }
        """;

    [Fact]
    public async Task The_shim_tells_the_dual_source_cases_apart()
    {
        if (!File.Exists("/usr/bin/xcrun")) return;   // needs Xcode's command line tools
        var root = TestPaths.RecipesRoot();
        var file = Path.Combine(root, "features", "d3dmetal-pso-fix.yml");
        var r = new RecipeResolver(root).Resolve(File.ReadAllText(file), file);
        var source = Assert.Single(r.Natives).Source;

        var dir = Directory.CreateTempSubdirectory("gamey-shim").FullName;
        try
        {
            var c = Path.Combine(dir, "t.c");
            var exe = Path.Combine(dir, "t");
            File.WriteAllText(c, "#define GAMEY_PSO_NO_HOOK 1\n" + source + Harness);
            var build = await Proc.RunAsync("/usr/bin/xcrun", ["clang", "-O1", "-Wall", "-Werror", "-Wno-unused-function", "-o", exe, c]);
            Assert.True(build.ExitCode == 0, build.Stderr + build.Stdout);
            var run = await Proc.RunAsync(exe, []);
            var lines = run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);

            Assert.Equal("graphics a=a b=b d=d none=0", lines[0]);
            Assert.Equal("shader known=1 target1=0 max=0 hash=ab", lines[1]);
            Assert.Equal("stream ok=1 case=a rts=1 fmt=28", lines[2]);
            Assert.Equal("default ok=1 case=0", lines[3]);
            Assert.Equal("unknown ok=0", lines[4]);
            // as 1: SRC1_COLOR/SRC1_ALPHA → ONE (2); state 2's alpha factors (5, 6) aren't SRC1 and stay
            Assert.Equal("fix as_one=1 s1=1:2/2/1/2 s2=1:1/2/5/6 game_untouched=1", lines[5]);
            // as 0: → ZERO (1) – pass 2 becomes Dst*0, which is why this is only the comparison option
            Assert.Equal("fix as_one=0 s1=1:2/1/1/1 s2=1:1/1/5/6 game_untouched=1", lines[6]);
            Assert.Equal("leave dual=0 plain=0", lines[7]);
            Assert.Equal("stream fixed=1 src=2 dst=1 game_untouched=1 none=left", lines[8]);
            // no-fp16 clears only the 16-bit bit (10-bit stays, neighbours untouched); without switches nothing changes;
            // wave32 sets both lane counts (TotalLaneCount stays); sm65 caps only above 6.5; other features never change
            Assert.Equal("caps opt=1:1,1,2 nosw=0:3 o1=1:32/32/4096 sm=1:65 low=0:60 o4=1:0,2 other=0:65535", lines[9]);
            Assert.Equal("cs sm=6.6 threads=256x1x1 wave=64..64 flags=waveops,native16 keys=spd_global_atomic", lines[10]);
            Assert.Equal("stream-cs ok=1 cs=1 ps=0", lines[11]);
            // 3 queries over 400 ns from now: first at the start, last at the end (a bracketing pair is exactly dur apart);
            // the next submission starts when the GPU is free (1400), not at 1100; a single query gets the end
            Assert.Equal("ts1 1000 1200 1400 end=1400", lines[12]);
            Assert.Equal("ts2 1600 end=1600", lines[13]);
            // GPU time from max(submit, previous completion) to completion; never negative
            Assert.Equal("busy 200 50 0", lines[14]);
            // EMA starts at the first value, then 80/20; QPC = ns / 100 (Wine's 10 MHz counter); frequency 1 GHz
            Assert.Equal("ema 10000000 12000000 qpc 1234567 freq 1000000000", lines[15]);
            // uint shader + R16G16B16A16_SINT (14) → UINT (12) in the copy only; already matching, an int shader on the
            // matching SINT-side format and a float shader are left alone (the int shader on UINT 12 becomes SINT 14)
            Assert.Equal("opts5 changed=0 desc=OPTIONS5 RaytracingTier=11 (DXR 1.1) RenderPassesTier=2", lines[16]);   // only reported, never changed
            Assert.Equal("int-targets sint=1:12 game=14 uint=0 int-shader=1:14 float=0 stream=1:12 game_untouched=1", lines[17]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task The_shim_builds_for_Rosetta_with_the_hook()
    {
        if (!File.Exists("/usr/bin/xcrun")) return;
        var root = TestPaths.RecipesRoot();
        var file = Path.Combine(root, "features", "d3dmetal-pso-fix.yml");
        var lib = Assert.Single(new RecipeResolver(root).Resolve(File.ReadAllText(file), file).Natives);
        var home = Directory.CreateTempSubdirectory("gamey-shim-home").FullName;
        try
        {
            var built = await new Gamey.Core.Bottles.NativeBuilder(home).EnsureAsync(lib);
            var info = await Proc.RunAsync("/usr/bin/lipo", ["-archs", built]);
            Assert.Equal("x86_64", info.Stdout.Trim());
            var stamp = File.GetLastWriteTimeUtc(built);
            Assert.Equal(built, await new Gamey.Core.Bottles.NativeBuilder(home).EnsureAsync(lib));   // same source: not built again
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(built));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void The_shim_log_is_summarised_per_case()
    {
        var report = PsoShimLog.Parse("d3dm-pso-1.log", [
            "shim active: 4 entries hooked in /x/D3DMetal (mode log)",
            "pso api=CreatePipelineState hr=0x80004005 case=a(blend-off,src1-factors) ps=ab rts=1 | rt0 en=0 src=16",
            "pso api=CreatePipelineState hr=0x80004005 case=a(blend-off,src1-factors) ps=cd rts=1 | rt0 en=0 src=18",
            "pso api=CreateGraphicsPipelineState hr=0x80004005 case=b(blend-on,no-SV_Target1) fixed=one ps=ef",
            "progress pipelines=5 failed=3 none=2 a=2 b=1 dual-ok=0 fixed=1",
            "summary pipelines=10 failed=3 none=7 a=2 b=1 dual-ok=0",
            "caps t=1.0 OPTIONS1 WaveOps=1 WaveLaneCountMin=32 WaveLaneCountMax=64 TotalLaneCount=4096 -> reported WaveLaneCountMin=32 WaveLaneCountMax=32",
            "caps t=1.0 feature=3 size=16",
            "cs api=CreateComputePipelineState t=2.0 hr=0x00000000 hash=aa bytes=10 sm=6.6 threads=8x8x1 wave=0..0 flags=0x4000(waveops) names=-",
            "cs api=CreateComputePipelineState t=9.5 hr=0x00000000 hash=bb bytes=10 sm=6.6 threads=256x1x1 wave=64..64 flags=0x44000(waveops,native16) names=spd_global_atomic",
        ]);
        Assert.Equal(1, report.Repaired);
        Assert.Equal(2, report.Caps.Count);
        Assert.Equal(2, report.ComputeShaders);
        Assert.Contains("hash=bb", Assert.Single(report.NotableCompute));

        var more = PsoShimLog.Parse("x.log", [
            "viewports t=2.8 2304x1489 x91489 1152x745 x30496",
            "queries t=0.5 GetTimestampFrequency: D3DMetal 60 Hz -> reported 1000000000 Hz (hr=0x00000000)",
        ]);
        Assert.Equal("viewports t=2.8 2304x1489 x91489 1152x745 x30496", Assert.Single(more.Viewports));
        Assert.Contains("60 Hz", Assert.Single(more.Queries));
        Assert.Single(report.Status);
        Assert.Equal(2, report.Cases["a(blend-off,src1-factors)"]);
        Assert.Equal(1, report.Cases["b(blend-on,no-SV_Target1)"]);
        Assert.Contains("ps=ab", report.Examples["a(blend-off,src1-factors)"]);
        Assert.StartsWith("summary", report.Summary);
    }
}
