using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Xunit;

namespace Gamey.Core.Tests.Engines;

public class Wow64SeedTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-seed").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static void F(string path, string text = "x") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

    private (BottleLayout Layout, string Wine) Setup(bool arm64Engine, int existing)
    {
        var engine = Path.Combine(_dir, "engine");
        F(Path.Combine(engine, "bin", "wine"));
        F(Path.Combine(engine, "lib/wine/i386-windows/rundll32.exe"), "32");
        F(Path.Combine(engine, "lib/wine/i386-windows/kernel32.dll"), "32k");
        F(Path.Combine(engine, "lib/wine/x86_64-windows/rundll32.exe"), "64");
        if (arm64Engine) F(Path.Combine(engine, "lib/wine/aarch64-windows/rundll32.exe"), "a64");
        var layout = new BottleLayout(Path.Combine(_dir, "bottle"));
        for (var i = 0; i < existing; i++) F(Path.Combine(layout.DriveC, "windows", "syswow64", $"f{i}.dll"));
        Directory.CreateDirectory(Path.Combine(layout.DriveC, "windows", "syswow64"));
        return (layout, Path.Combine(engine, "bin", "wine"));
    }

    [Fact]
    public async Task An_arm64_engine_with_an_empty_syswow64_gets_its_32_bit_dlls()
    {
        var (layout, wine) = Setup(arm64Engine: true, existing: 1);   // 1 = DXVK's d3d9.dll put there first
        Assert.True(Wow64Seed.Needed(layout, wine));

        await Wow64Seed.ApplyAsync(layout, wine);

        var sysWow = Path.Combine(layout.DriveC, "windows", "syswow64");
        Assert.Equal("32", File.ReadAllText(Path.Combine(sysWow, "rundll32.exe")));
        Assert.Equal("32k", File.ReadAllText(Path.Combine(sysWow, "kernel32.dll")));
        Assert.True(File.Exists(Path.Combine(sysWow, "f0.dll")));     // what was there stays
    }

    [Fact]
    public async Task An_existing_file_is_never_overwritten()
    {
        var (layout, wine) = Setup(arm64Engine: true, existing: 0);
        var mine = Path.Combine(layout.DriveC, "windows", "syswow64", "kernel32.dll");
        File.WriteAllText(mine, "dxvk or whatever");
        await Wow64Seed.ApplyAsync(layout, wine);
        Assert.Equal("dxvk or whatever", File.ReadAllText(mine));
    }

    [Fact]
    public void Intel_engines_and_filled_prefixes_are_left_alone()
    {
        var (intel, intelWine) = Setup(arm64Engine: false, existing: 1);
        Assert.False(Wow64Seed.Needed(intel, intelWine));

        Directory.Delete(_dir, true);
        Directory.CreateDirectory(_dir);
        var (full, fullWine) = Setup(arm64Engine: true, existing: Wow64Seed.InstalledAtLeast + 1);
        Assert.False(Wow64Seed.Needed(full, fullWine));
    }
}
