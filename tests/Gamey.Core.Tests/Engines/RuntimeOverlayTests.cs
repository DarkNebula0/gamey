using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests.Engines;

public class RuntimeOverlayTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-overlay").FullName;
    private string Home => Path.Combine(_dir, "home");
    private string Recipes => Path.Combine(_dir, "recipes");
    public void Dispose() => Directory.Delete(_dir, true);

    private static void F(string path, string text = "x") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    [Fact]
    public async Task Thirty_two_bit_dlls_go_into_syswow64_and_64_bit_ones_into_system32()
    {
        F(Path.Combine(Recipes, "runtimes", "rt.yml"), "name: rt\nkind: runtime\nversions:\n  \"1\":\n    copy:\n      - from: x\n        to: y\n    options:\n      dx9:\n        dlls: [d3d9.dll]\n");
        var rt = Path.Combine(Home, "runtimes", "rt", "1");
        F(Path.Combine(rt, "runtime.yml"), "name: rt\n");
        F(Path.Combine(rt, "lib/wine/i386-windows/d3d9.dll"), "32-bit");
        F(Path.Combine(rt, "lib/wine/x86_64-windows/d3d9.dll"), "64-bit");
        F(Path.Combine(rt, "lib/wine/i386-windows/d3d11.dll"), "not asked for");
        var layout = new BottleLayout(Path.Combine(_dir, "bottle"));
        Directory.CreateDirectory(Path.Combine(layout.DriveC, "windows", "system32"));
        Directory.CreateDirectory(Path.Combine(layout.DriveC, "windows", "syswow64"));

        var done = await RuntimeOverlay.ApplyAsync(Home, Recipes, layout, [new RuntimeUse { Name = "rt", Version = "1", Options = ["dx9"] }]);

        Assert.Equal("32-bit", File.ReadAllText(Path.Combine(layout.DriveC, "windows", "syswow64", "d3d9.dll")));
        Assert.Equal("64-bit", File.ReadAllText(Path.Combine(layout.DriveC, "windows", "system32", "d3d9.dll")));
        Assert.False(File.Exists(Path.Combine(layout.DriveC, "windows", "syswow64", "d3d11.dll")));
        Assert.Contains("rt: syswow64/d3d9.dll", done);
        Assert.Empty(await RuntimeOverlay.ApplyAsync(Home, Recipes, layout, [new RuntimeUse { Name = "rt", Version = "1", Options = ["dx9"] }]));   // nothing to redo
    }
}
