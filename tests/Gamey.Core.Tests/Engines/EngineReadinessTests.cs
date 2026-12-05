using Gamey.Core.Engines;
using Xunit;

namespace Gamey.Core.Tests.Engines;

/// <summary>"Can this Mac build the engine?" in plain words, sorted into what Gamey does and what needs the person.</summary>
public class EngineReadinessTests
{
    private sealed class FakeProbe : IToolProbe
    {
        public Dictionary<string, string> Tools { get; } = new();
        public bool Rosetta { get; set; } = true;
        public string? Find(string tool) => Tools.GetValueOrDefault(tool);
        public string? VersionOutput(string path) => "tool 9.9";
        public bool RosettaWorks() => Rosetta;
        public bool Exists(string path) => false;
    }

    private static readonly EngineDefinition Engine = new()
    {
        Needs = ["rosetta", "bison 3.8", "mingw", "flex", "make"],
        Dependencies =
        [
            new EngineDependency { Name = "llvm-mingw", Role = "tool" },
            new EngineDependency { Name = "bison", Role = "tool" },
            new EngineDependency { Name = "freetype", Role = "library" },
        ],
    };

    private const long Plenty = 100L * 1024 * 1024 * 1024;

    [Fact]
    public void A_fresh_mac_needs_the_command_line_tools_and_rosetta_and_gamey_does_the_rest()
    {
        var probe = new FakeProbe { Rosetta = false };
        var list = new EngineReadiness("/h", probe, sdkInstalled: () => false, freeBytes: _ => Plenty).Check(Engine);

        Assert.Equal(PrerequisiteFix.CommandLineTools, list.Single(p => p.Title.StartsWith("Apple")).Fix);
        Assert.Equal(PrerequisiteFix.Rosetta, list.Single(p => p.Title == "Rosetta").Fix);
        Assert.All(list.Where(p => p.Title.Contains("build tool")), p => Assert.Equal(PrerequisiteFix.GameyInstalls, p.Fix));
        Assert.Contains(list, p => p.Title.StartsWith("bison"));
        Assert.Contains(list, p => p.Title.StartsWith("mingw"));
        Assert.DoesNotContain(list, p => p.Title.StartsWith("flex") || p.Title.StartsWith("make"));   // they come with the Command Line Tools
        Assert.Equal(2, list.Count(p => p.Blocks));
    }

    [Fact]
    public void A_ready_mac_has_nothing_that_blocks()
    {
        var probe = new FakeProbe();
        foreach (var t in new[] { "bison", "flex", "make", "x86_64-w64-mingw32-clang", "i686-w64-mingw32-clang" }) probe.Tools[t] = "/bin/" + t;
        var list = new EngineReadiness("/h", probe, sdkInstalled: () => true, freeBytes: _ => Plenty).Check(Engine);

        Assert.DoesNotContain(list, p => !p.Ok);
    }

    [Fact]
    public void Too_little_disk_space_blocks_and_says_how_much_is_needed()
    {
        var list = new EngineReadiness("/h", new FakeProbe(), sdkInstalled: () => true, freeBytes: _ => 3L * 1024 * 1024 * 1024).Check(Engine);

        var disk = list.Single(p => p.Title == "Disk space");
        Assert.True(disk.Blocks);
        Assert.Contains("3 GB free", disk.Detail);
    }

    [Fact]
    public void An_engine_that_is_already_built_needs_nothing() =>
        Assert.Empty(new EngineReadiness("/h", new FakeProbe { Rosetta = false }, () => false, _ => 0).Check(Engine, alreadyBuilt: true));
}
