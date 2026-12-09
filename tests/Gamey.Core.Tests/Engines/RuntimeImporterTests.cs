using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Util;
using Xunit;

namespace Gamey.Core.Tests.Engines;

public class RuntimeImporterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-import").FullName;
    private string Home => Path.Combine(_dir, "home");
    private string Recipes => Path.Combine(_dir, "recipes");

    public RuntimeImporterTests()
    {
        Directory.CreateDirectory(Path.Combine(Recipes, "runtimes"));
        // The real shipped runtime recipe, so the test follows whatever file list it declares.
        File.Copy(Path.Combine(TestPaths.RecipesRoot(), "runtimes", "d3dmetal.yml"), Path.Combine(Recipes, "runtimes", "d3dmetal.yml"));
    }

    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>A stand-in for Apple's disk image contents, laid out as the recipe expects.</summary>
    private string FakeToolkit(string name = "toolkit", bool withShared = true)
    {
        var root = Path.Combine(_dir, name);
        void F(string rel, string text = "x") { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
        F("redist/lib/external/D3DMetal.framework/Versions/A/D3DMetal", "framework binary");
        F("redist/lib/external/D3DMetal.framework/Resources/Info.plist");
        if (withShared) F("redist/lib/external/libd3dshared.dylib", "shared");
        foreach (var d in new[] { "d3d11", "d3d12", "dxgi", "nvapi64" }) F($"redist/lib/wine/x86_64-windows/{d}.dll", d);
        foreach (var d in new[] { "d3d11", "d3d12", "dxgi" }) F($"redist/lib/wine/x86_64-unix/{d}.so", d);
        F("README.txt");
        return root;
    }

    private RuntimeImporter Importer() => new(Home, Recipes);

    [Fact]
    public async Task Imports_from_a_tar_archive_checked_against_its_sha256()
    {
        var src = Path.Combine(_dir, "dxvk-src");
        foreach (var d in new[] { "d3d9", "d3d8" }) { var f = Path.Combine(src, "dxvk-9.9", "x32", d + ".dll"); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, d); }
        var tar = Path.Combine(_dir, "dxvk-9.9.tar.gz");
        Assert.True((await Proc.RunAsync("/usr/bin/tar", ["-czf", tar, "-C", src, "dxvk-9.9"])).Ok);
        var sha = await RuntimeImporter.Sha256Async(tar);
        File.WriteAllText(Path.Combine(Recipes, "runtimes", "dx.yml"),
            $"name: dx\nkind: runtime\nversions:\n  \"9.9\":\n    download:\n      type: direct\n      url: https://example.invalid/dxvk-9.9.tar.gz\n      sha256: {sha}\n    copy:\n      - from: dxvk-9.9/x32/*.dll\n        to: lib/wine/i386-windows/\n");

        var result = await Importer().ImportAsync("dx", "9.9", tar);
        Assert.Equal("d3d9", File.ReadAllText(Path.Combine(result.Dir, "lib/wine/i386-windows/d3d9.dll")));
        Assert.Contains("lib/wine/i386-windows/d3d8.dll", result.Files);

        File.WriteAllText(Path.Combine(Recipes, "runtimes", "dx.yml"), File.ReadAllText(Path.Combine(Recipes, "runtimes", "dx.yml")).Replace(sha, new string('0', 64)));
        await Assert.ThrowsAsync<BottleException>(() => Importer().ImportAsync("dx", "9.9", tar));
    }

    [Fact]
    public async Task Imports_exactly_the_files_the_recipe_lists_from_a_folder()
    {
        var result = await Importer().ImportAsync("d3dmetal", "4.0-beta3", FakeToolkit());

        var dir = Path.Combine(Home, "runtimes", "d3dmetal", "4.0-beta3");
        Assert.Equal(dir, result.Dir);
        Assert.Equal("framework binary", File.ReadAllText(Path.Combine(dir, "lib/external/D3DMetal.framework/Versions/A/D3DMetal")));
        Assert.Equal("shared", File.ReadAllText(Path.Combine(dir, "lib/external/libd3dshared.dylib")));
        Assert.Equal("d3d12", File.ReadAllText(Path.Combine(dir, "lib/wine/x86_64-windows/d3d12.dll")));
        Assert.True(File.Exists(Path.Combine(dir, "lib/wine/x86_64-windows/nvapi64.dll")));
        Assert.False(File.Exists(Path.Combine(dir, "README.txt")));                    // only what the recipe lists
        Assert.Contains("lib/external/libd3dshared.dylib", result.Files);
        Assert.Contains("version: \"4.0-beta3\"", File.ReadAllText(Path.Combine(dir, "runtime.yml")));
        Assert.True(new RuntimeStore(Home).IsImported("d3dmetal", "4.0-beta3"));
        Assert.False(Directory.Exists(dir + ".importing"));
    }

    /// <summary>Apple's layout: a disk image that contains another disk image, which holds the files.</summary>
    private string NestedImage(string toolkit, out string sha)
    {
        var inner = Path.Combine(_dir, "inner");
        Directory.CreateDirectory(inner);
        var innerName = "Evaluation environment for Windows games 4.0 beta 3.dmg";
        var made = Proc.Run("/usr/bin/hdiutil", ["create", "-quiet", "-srcfolder", toolkit, "-volname", "GameyInnerToolkit", "-format", "UDZO", "-ov", Path.Combine(inner, innerName)]);
        Assert.True(made.Ok, made.Stderr);
        File.WriteAllText(Path.Combine(inner, "Read Me.txt"), "outer");
        var dmg = Path.Combine(_dir, "toolkit.dmg");
        made = Proc.Run("/usr/bin/hdiutil", ["create", "-quiet", "-srcfolder", inner, "-volname", "GameyOuterToolkit", "-format", "UDZO", "-ov", dmg]);
        Assert.True(made.Ok, made.Stderr);
        sha = RuntimeImporter.Sha256Async(dmg).GetAwaiter().GetResult();
        return dmg;
    }

    private void PinChecksum(string sha)
    {
        var file = Path.Combine(Recipes, "runtimes", "d3dmetal.yml");
        File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), "sha256: [0-9a-f]{64}", "sha256: " + sha));
    }

    [Fact]
    public async Task Imports_from_a_disk_image_inside_a_disk_image_and_leaves_nothing_mounted()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var dmg = NestedImage(FakeToolkit(), out var sha);
        PinChecksum(sha);

        await Importer().ImportAsync("d3dmetal", "4.0-beta3", dmg);

        Assert.True(File.Exists(Path.Combine(Home, "runtimes/d3dmetal/4.0-beta3/lib/wine/x86_64-windows/d3d11.dll")));
        Assert.True(File.Exists(Path.Combine(Home, "runtimes/d3dmetal/4.0-beta3/lib/wine/x86_64-unix/d3d11.so")));
        Assert.False(Directory.Exists("/Volumes/GameyOuterToolkit"));
        Assert.False(Directory.Exists("/Volumes/GameyInnerToolkit"));
        Assert.Contains("source: toolkit.dmg", File.ReadAllText(Path.Combine(Home, "runtimes/d3dmetal/4.0-beta3/runtime.yml")));   // file name only, no personal path
    }

    [Fact]
    public async Task A_file_that_isnt_the_one_in_the_recipe_is_refused_before_anything_is_opened()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var dmg = NestedImage(FakeToolkit(), out _);   // checksum differs from the one pinned in the recipe
        var ex = await Assert.ThrowsAsync<BottleException>(() => Importer().ImportAsync("d3dmetal", "4.0-beta3", dmg));
        Assert.Contains("checksum differs", ex.Message);
        Assert.False(new RuntimeStore(Home).IsImported("d3dmetal", "4.0-beta3"));
    }

    [Fact]
    public async Task A_disk_image_without_the_inner_image_says_what_it_does_contain()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var plain = Path.Combine(_dir, "plain.dmg");
        var folder = FakeToolkit("plainfolder");
        Assert.True(Proc.Run("/usr/bin/hdiutil", ["create", "-quiet", "-srcfolder", folder, "-volname", "GameyPlain", "-format", "UDZO", "-ov", plain]).Ok);
        PinChecksum(await RuntimeImporter.Sha256Async(plain));
        var ex = await Assert.ThrowsAsync<BottleException>(() => Importer().ImportAsync("d3dmetal", "4.0-beta3", plain));
        Assert.Contains("Evaluation environment for Windows games 4.0 beta 3.dmg", ex.Message);
        Assert.Contains("redist", ex.Message);
        Assert.False(Directory.Exists("/Volumes/GameyPlain"));
    }

    [Fact]
    public async Task Missing_files_are_listed_with_what_is_actually_there_and_nothing_is_kept()
    {
        var ex = await Assert.ThrowsAsync<BottleException>(() => Importer().ImportAsync("d3dmetal", "4.0-beta3", FakeToolkit(withShared: false)));
        Assert.Contains("redist/lib/external/libd3dshared.dylib", ex.Message);
        Assert.Contains("README.txt", ex.Message);
        Assert.Contains("redist", ex.Message);
        Assert.False(new RuntimeStore(Home).IsImported("d3dmetal", "4.0-beta3"));
        Assert.False(Directory.Exists(Path.Combine(Home, "runtimes", "d3dmetal", "4.0-beta3.importing")));
    }

    [Fact]
    public async Task Importing_again_replaces_the_old_copy()
    {
        var importer = Importer();
        await importer.ImportAsync("d3dmetal", "4.0-beta3", FakeToolkit());
        var stale = Path.Combine(Home, "runtimes/d3dmetal/4.0-beta3/stale.txt");
        File.WriteAllText(stale, "old");
        await importer.ImportAsync("d3dmetal", "4.0-beta3", FakeToolkit("toolkit2"));
        Assert.False(File.Exists(stale));
        Assert.True(new RuntimeStore(Home).IsImported("d3dmetal", "4.0-beta3"));
    }

    [Fact]
    public async Task Unknown_runtime_version_or_source_are_explained()
    {
        var importer = Importer();
        Assert.Contains("no runtime called 'nope'", (await Assert.ThrowsAsync<BottleException>(() => importer.ImportAsync("nope", "1", FakeToolkit()))).Message);
        Assert.Contains("no version '9'", (await Assert.ThrowsAsync<BottleException>(() => importer.ImportAsync("d3dmetal", "9", FakeToolkit()))).Message);
        Assert.Contains("doesn't exist", (await Assert.ThrowsAsync<BottleException>(() => importer.ImportAsync("d3dmetal", "4.0-beta3", "/no/such/thing"))).Message);
        var notDmg = Path.Combine(_dir, "file.zip"); File.WriteAllText(notDmg, "x");
        Assert.Contains(".dmg", (await Assert.ThrowsAsync<BottleException>(() => importer.ImportAsync("d3dmetal", "4.0-beta3", notDmg))).Message);
    }
}

public class ImportRecordsChecksumsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-import-hash").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task An_import_records_the_checksum_of_every_file_so_a_later_check_can_tell_if_anything_changed()
    {
        var recipes = Path.Combine(_dir, "recipes");
        Directory.CreateDirectory(Path.Combine(recipes, "runtimes"));
        File.Copy(Path.Combine(TestPaths.RecipesRoot(), "runtimes", "d3dmetal.yml"), Path.Combine(recipes, "runtimes", "d3dmetal.yml"));
        var root = Path.Combine(_dir, "toolkit");
        void F(string rel, string text) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
        F("redist/lib/external/D3DMetal.framework/Versions/A/D3DMetal", "framework");
        F("redist/lib/external/libd3dshared.dylib", "shared");
        foreach (var d in new[] { "d3d11", "dxgi" }) { F($"redist/lib/wine/x86_64-windows/{d}.dll", d); F($"redist/lib/wine/x86_64-unix/{d}.so", d); }

        var home = Path.Combine(_dir, "home");
        var result = await new RuntimeImporter(home, recipes).ImportAsync("d3dmetal", "4.0-beta3", root);

        var recorded = RuntimeManifest.Recorded(result.Dir);
        Assert.Equal(RuntimeManifest.Compute(result.Dir), recorded);
        Assert.Contains("lib/wine/x86_64-windows/d3d11.dll", recorded.Keys);
        Assert.Contains("lib/external/D3DMetal.framework/Versions/A/D3DMetal", recorded.Keys);
        Assert.DoesNotContain("runtime.yml", recorded.Keys);
    }
}
