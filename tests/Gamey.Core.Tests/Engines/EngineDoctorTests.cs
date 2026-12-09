using Gamey.Core.Engines;
using Xunit;

namespace Gamey.Core.Tests.Engines;

public class EngineDoctorTests
{
    private sealed class FakeProbe : IToolProbe
    {
        public Dictionary<string, string> Tools { get; } = new();          // name → path
        public Dictionary<string, string> Versions { get; } = new();       // path → --version line
        public bool Rosetta { get; set; } = true;
        public HashSet<string> Present { get; } = new();
        public string? Find(string tool) => Tools.GetValueOrDefault(tool);
        public string? VersionOutput(string path) => Versions.GetValueOrDefault(path);
        public bool RosettaWorks() => Rosetta;
        public bool Exists(string path) => Present.Contains(path);
    }

    private static EngineDefinition Engine(params string[] needs) => new() { Needs = needs.ToList() };

    [Theory]
    [InlineData("bison (GNU Bison) 3.8.2", "3.8.2")]
    [InlineData("GNU Bison 2.3", "2.3")]
    [InlineData("flex 2.6.4", "2.6.4")]
    [InlineData("nothing here", null)]
    public void Versions_are_read_from_tool_output(string text, string? expected) =>
        Assert.Equal(expected, EngineDoctor.ParseVersion(text)?.ToString());

    [Fact]
    public void Old_and_missing_tools_come_with_a_fix()
    {
        var p = new FakeProbe();
        p.Tools["bison"] = "/usr/bin/bison"; p.Versions["/usr/bin/bison"] = "bison (GNU Bison) 2.3";
        p.Tools["make"] = "/usr/bin/make";
        var checks = new EngineDoctor("/h", p).Check(Engine("bison 3.8", "flex", "make")).ToDictionary(c => c.Need);

        Assert.False(checks["bison 3.8"].Ok);
        Assert.Contains("version 2.3", checks["bison 3.8"].Detail);
        Assert.Contains("3.8 or newer", checks["bison 3.8"].Detail);
        Assert.Contains("brew install bison", checks["bison 3.8"].Hint);
        Assert.Contains("engine prepare", checks["bison 3.8"].Hint);
        Assert.False(checks["flex"].Ok);
        Assert.Contains("brew install flex", checks["flex"].Hint);
        Assert.True(checks["make"].Ok);
    }

    [Fact]
    public void A_new_enough_tool_passes()
    {
        var p = new FakeProbe();
        p.Tools["bison"] = "/opt/homebrew/opt/bison/bin/bison"; p.Versions["/opt/homebrew/opt/bison/bin/bison"] = "bison (GNU Bison) 3.8.2";
        var c = Assert.Single(new EngineDoctor("/h", p).Check(Engine("bison 3.8")));
        Assert.True(c.Ok);
        Assert.Contains("3.8.2", c.Detail);
    }

    [Fact]
    public void Special_needs_have_their_own_checks_and_hints()
    {
        var p = new FakeProbe { Rosetta = false };
        var checks = new EngineDoctor("/home/g", p).Check(Engine("rosetta", "x86_64-homebrew", "mingw")).ToDictionary(c => c.Need);
        Assert.False(checks["rosetta"].Ok);
        Assert.Contains("softwareupdate --install-rosetta", checks["rosetta"].Hint);
        Assert.False(checks["x86_64-homebrew"].Ok);
        Assert.Contains("arch -x86_64", checks["x86_64-homebrew"].Hint);
        Assert.False(checks["mingw"].Ok);
        Assert.Contains("64-bit and 32-bit", checks["mingw"].Detail);
        Assert.Contains("engine prepare", checks["mingw"].Hint);

        p.Rosetta = true; p.Present.Add("/usr/local/bin/brew"); p.Tools["x86_64-w64-mingw32-clang"] = "/x/bin/x86_64-w64-mingw32-clang"; p.Tools["i686-w64-mingw32-gcc"] = "/x/bin/i686-w64-mingw32-gcc";
        Assert.All(new EngineDoctor("/home/g", p).Check(Engine("rosetta", "x86_64-homebrew", "mingw")), c => Assert.True(c.Ok));
    }

    [Fact]
    public void An_arm64_engine_needs_the_ARM64_and_32_bit_cross_compilers()
    {
        var p = new FakeProbe();
        p.Tools["x86_64-w64-mingw32-clang"] = "/x/bin/x86_64-w64-mingw32-clang"; p.Tools["i686-w64-mingw32-clang"] = "/x/bin/i686-w64-mingw32-clang";
        var arm = new EngineDefinition { Architecture = "arm64", Needs = ["mingw"] };
        var c = Assert.Single(new EngineDoctor("/h", p).Check(arm));
        Assert.False(c.Ok);
        Assert.Contains("ARM64", c.Detail);

        p.Tools["aarch64-w64-mingw32-clang"] = "/x/bin/aarch64-w64-mingw32-clang";
        c = Assert.Single(new EngineDoctor("/h", p).Check(arm));
        Assert.True(c.Ok);
        Assert.Contains("aarch64-w64-mingw32-clang", c.Detail);
    }

    [Fact]
    public void Cross_arch_signing_is_checked_against_the_users_own_settings()
    {
        var missing = Assert.Single(new EngineDoctor("/h", new FakeProbe(), () => new CodeSigning(null, null)).Check(Engine("cross-arch-signing")));
        Assert.False(missing.Ok);
        Assert.Contains("developer account", missing.Detail);
        Assert.Contains("provisioning_profile", missing.Hint);

        var adHoc = Assert.Single(new EngineDoctor("/h", new FakeProbe(), () => new CodeSigning("-", "/p")).Check(Engine("cross-arch-signing")));
        Assert.False(adHoc.Ok);
        Assert.Contains("ad hoc", adHoc.Detail);
    }
}
