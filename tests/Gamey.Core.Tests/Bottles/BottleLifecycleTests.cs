using Gamey.Core.Bottles;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

public class BottleLifecycleTests : BottleTestBase
{
    [Fact]
    public async Task Without_an_engine_the_bottle_waits_and_can_be_initialized_later()
    {
        var withoutWine = Service(wineAvailable: false);
        var bottle = await withoutWine.CreateAsync("ow", "overwatch-steam");

        Assert.Equal(BottleStatus.NeedsEngine, bottle.Status);
        Assert.Empty(Wine.Commands);
        Assert.False(File.Exists(bottle.Layout.SystemReg));
        Assert.Contains("hasn't been built yet", File.ReadAllText(bottle.Layout.InitLog));

        var later = await Service(wineAvailable: true).InitializeAsync("ow");
        Assert.Equal(BottleStatus.Ready, later.Status);
        Assert.True(File.Exists(later.Layout.SystemReg));
        Assert.Equal(FakeWineProgram, Service().Get("ow").Lock!.WineProgram);
    }

    [Fact]
    public async Task A_recipe_without_an_engine_just_needs_wine()
    {
        WriteRecipe("plain", "name: Plain\n");
        var bottle = await Service(wineAvailable: false).CreateAsync("plain", "plain");
        Assert.Equal(BottleStatus.NeedsWine, bottle.Status);
        Assert.Contains("No Wine", File.ReadAllText(bottle.Layout.InitLog));
    }

    private string BuiltEngine(Gamey.Core.Bottles.Bottle first)
    {
        var s = first.Config.Settings;
        var engineWine = new Gamey.Core.Engines.EngineStore(Home).WineFor(s.Engine!, s.EngineFingerprint!);
        Directory.CreateDirectory(Path.GetDirectoryName(engineWine)!);
        File.WriteAllText(engineWine, "");
        var lib = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(engineWine))!, "lib", "wine", "x86_64-windows");
        Directory.CreateDirectory(lib);
        File.WriteAllText(Path.Combine(lib, "d3d11.dll"), "wine's own");
        return engineWine;
    }

    [Fact]
    public async Task A_built_engine_is_used_and_placeholders_point_into_it()
    {
        var svc = Service(wineAvailable: false);
        var first = await svc.CreateAsync("ow", "overwatch-steam");
        var engineWine = BuiltEngine(first);

        var ready = await svc.InitializeAsync("ow");

        // The recipe uses Metal, so the bottle runs on a copy of the engine that has Apple's files merged in; the built engine itself is untouched.
        Assert.Equal(BottleStatus.Ready, ready.Status);
        var engineDir = Path.GetDirectoryName(Path.GetDirectoryName(engineWine))!;
        var derivedDir = engineDir + "+d3dmetal-4.0-beta3";
        Assert.Equal(Path.Combine(derivedDir, "bin", "wine"), Wine.Commands[0].Program);
        Assert.Equal("wine's own", File.ReadAllText(Path.Combine(engineDir, "lib/wine/x86_64-windows/d3d11.dll")));
        Assert.Equal("apple's", File.ReadAllText(Path.Combine(derivedDir, "lib/wine/x86_64-windows/d3d11.dll")));
        Assert.True(File.Exists(Path.Combine(derivedDir, "lib/external/libd3dshared.dylib")));
        Assert.Equal($"{derivedDir}/lib/external/libd3dshared.dylib", Wine.Commands[0].Env["CX_APPLEGPTK_LIBD3DSHARED_PATH"]);
        Assert.Equal($"{derivedDir}/lib/external/D3DMetal.framework/D3DMetal", Wine.Commands[0].Env["D3DMETAL_FRAMEWORK_PATH"]);
        Assert.Equal($"{derivedDir}/lib/external:{derivedDir}/lib:/usr/lib", Wine.Commands[0].Env["DYLD_FALLBACK_LIBRARY_PATH"]);
        Assert.Equal(Path.Combine(derivedDir, "bin", "wine"), svc.Get("ow").Lock!.WineProgram);
    }

    [Fact]
    public async Task The_engine_copy_is_made_once_and_remade_when_the_runtime_is_imported_again()
    {
        var svc = Service(wineAvailable: false);
        var engineWine = BuiltEngine(await svc.CreateAsync("ow", "overwatch-steam"));
        await svc.InitializeAsync("ow");
        var derived = Path.GetDirectoryName(Path.GetDirectoryName(engineWine))! + "+d3dmetal-4.0-beta3";
        var d3d = Path.Combine(derived, "lib/wine/x86_64-windows/d3d11.dll");
        File.WriteAllText(Path.Combine(derived, "lib/leftover-from-first-copy"), "x");

        await svc.InitializeAsync("ow");                                   // nothing changed: the copy is reused
        Assert.True(File.Exists(Path.Combine(derived, "lib/leftover-from-first-copy")));

        File.WriteAllText(Path.Combine(new Gamey.Core.Engines.RuntimeStore(Home).DirFor("d3dmetal", "4.0-beta3"), "lib/wine/x86_64-windows/d3d11.dll"), "apple's, newer");
        File.AppendAllText(Path.Combine(new Gamey.Core.Engines.RuntimeStore(Home).DirFor("d3dmetal", "4.0-beta3"), "runtime.yml"), "imported: again\n");
        await svc.InitializeAsync("ow");                                   // imported again: the copy is rebuilt
        Assert.Equal("apple's, newer", File.ReadAllText(d3d));
        Assert.False(File.Exists(Path.Combine(derived, "lib/leftover-from-first-copy")));
        Assert.False(Directory.Exists(derived + ".making"));
    }

    [Fact]
    public async Task A_wine_chosen_by_hand_is_never_replaced_by_an_engine_copy()
    {
        var svc = Service(wineAvailable: true);   // GAMEY_WINE points at a fake Wine
        await svc.CreateAsync("ow", "overwatch-steam");
        Assert.Equal(FakeWineProgram, Wine.Commands[0].Program);
    }

    [Fact]
    public async Task A_wine_on_the_path_never_stands_in_for_a_recipes_engine()
    {
        var onPath = Path.Combine(Home, "bin");
        Directory.CreateDirectory(onPath);
        File.WriteAllText(Path.Combine(onPath, "wine"), "");
        var svc = new BottleService(Home, Recipes, Wine, new WineLocator(Home, k => k == "PATH" ? onPath : null));
        Assert.Equal(BottleStatus.NeedsEngine, (await svc.CreateAsync("ow", "overwatch-steam")).Status);
        Assert.Equal(BottleStatus.Ready, (await svc.CreateAsync("plain-wine", WritePlain())).Status);   // but a recipe without an engine may use it

        string WritePlain() { WriteRecipe("plain2", "name: Plain\n"); return "plain2"; }
    }

    [Fact]
    public async Task Failed_wine_is_reported_with_a_log_and_retry_works()
    {
        Wine.FailBoot = true;
        var bottle = await Service().CreateAsync("ow", "overwatch-steam");
        Assert.Equal(BottleStatus.Failed, bottle.Status);
        Assert.Contains("something went wrong", File.ReadAllText(bottle.Layout.InitLog));
        Assert.Single(Wine.Commands);                                  // stops after the failing step

        Wine.FailBoot = false;
        Assert.Equal(BottleStatus.Ready, (await Service().InitializeAsync("ow")).Status);
    }

    [Fact]
    public async Task Incomplete_prefix_counts_as_failed()
    {
        Wine.SkipPrefix = true;
        var bottle = await Service().CreateAsync("ow", "overwatch-steam");
        Assert.Equal(BottleStatus.Failed, bottle.Status);
        Assert.Contains("incomplete", File.ReadAllText(bottle.Layout.InitLog));
    }

    [Fact]
    public async Task Broken_recipe_leaves_nothing_behind()
    {
        WriteRecipe("broken", "name: broken\nuses:\n  - recipe: does-not-exist\n");
        var ex = await Assert.ThrowsAsync<BottleException>(() => Service().CreateAsync("x", "broken"));
        Assert.Contains("does-not-exist", ex.Message);
        Assert.False(Directory.Exists(Path.Combine(Home, "bottles", "x")));
        Assert.Empty(Wine.Commands);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!!")]
    public async Task Bad_names_are_rejected(string name) =>
        await Assert.ThrowsAsync<BottleException>(() => Service().CreateAsync(name, "overwatch-steam"));

    [Fact]
    public async Task Unknown_recipe_and_duplicate_name_are_rejected()
    {
        var svc = Service();
        await Assert.ThrowsAsync<BottleException>(() => svc.CreateAsync("a", "nope"));
        await Assert.ThrowsAsync<BottleException>(() => svc.CreateAsync("a", "../overwatch-steam"));
        await svc.CreateAsync("a", "overwatch-steam");
        var ex = await Assert.ThrowsAsync<BottleException>(() => svc.CreateAsync("A", "overwatch-steam"));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task List_returns_all_bottles_by_name_order()
    {
        var svc = Service();
        await svc.CreateAsync("Zed", "overwatch-steam");
        await svc.CreateAsync("Alpha", "overwatch-battlenet");
        Assert.Equal(new[] { "alpha", "zed" }, svc.List().Select(b => b.Slug));
        Assert.Equal("overwatch-battlenet", svc.Get("alpha").Config.Recipe);
    }

    [Fact]
    public async Task Delete_removes_only_that_bottle()
    {
        var svc = Service();
        await svc.CreateAsync("keep", "overwatch-steam");
        await svc.CreateAsync("drop", "overwatch-steam");
        svc.Delete("drop");
        Assert.False(Directory.Exists(Path.Combine(Home, "bottles", "drop")));
        Assert.Equal(new[] { "keep" }, svc.List().Select(b => b.Slug));
        Assert.Throws<BottleException>(() => svc.Delete("drop"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../bottles")]
    [InlineData("/tmp")]
    [InlineData("a/b")]
    [InlineData("")]
    public void Delete_refuses_paths_outside_the_bottles_folder(string slug)
    {
        Directory.CreateDirectory(Path.Combine(Home, "bottles"));
        Assert.Throws<BottleException>(() => Service().Delete(slug));
        Assert.True(Directory.Exists(Home));
    }

    [Fact]
    public void Delete_refuses_a_symlinked_bottle_and_keeps_the_target()
    {
        var target = Directory.CreateTempSubdirectory("gamey-precious").FullName;
        File.WriteAllText(Path.Combine(target, "important.txt"), "keep me");
        try
        {
            Directory.CreateDirectory(Path.Combine(Home, "bottles"));
            Directory.CreateSymbolicLink(Path.Combine(Home, "bottles", "sneaky"), target);
            Assert.Throws<BottleException>(() => Service().Delete("sneaky"));
            Assert.True(File.Exists(Path.Combine(target, "important.txt")));
        }
        finally { Directory.Delete(target, true); }
    }

    [Fact]
    public async Task Recreate_resets_the_prefix_keeps_mods_and_picks_up_recipe_changes()
    {
        var svc = Service();
        var bottle = await svc.CreateAsync("ow", "overwatch-steam");
        File.WriteAllText(Path.Combine(bottle.Layout.Prefix, "junk-from-a-broken-experiment.txt"), "x");
        File.WriteAllText(Path.Combine(bottle.Layout.Mods, "my-hook.dll"), "mine");
        Wine.Commands.Clear();

        File.WriteAllText(Path.Combine(Recipes, "overwatch-steam.yml"), File.ReadAllText(Path.Combine(Recipes, "overwatch-steam.yml"))
            + "\nenvironment:\n  NEW_SETTING: \"yes\"\n");

        var again = await svc.RecreateAsync("ow");

        Assert.False(File.Exists(Path.Combine(again.Layout.Prefix, "junk-from-a-broken-experiment.txt")));
        Assert.True(File.Exists(Path.Combine(again.Layout.Mods, "my-hook.dll")));
        Assert.True(File.Exists(again.Layout.SystemReg));                 // initialized again
        Assert.Equal(6, Wine.Commands.Count);   // wineboot, winecfg, the three shared-Steam registry values and the shared machine id
        Assert.Equal(BottleStatus.Ready, again.Status);
        Assert.Equal("2026-12-02T12:00:00Z", again.Config.Created);        // original creation date kept
        Assert.NotNull(again.Config.Recreated);
        Assert.Equal("yes", again.Config.Settings.Environment["NEW_SETTING"]);
        Assert.Equal("yes", Wine.Commands[0].Env["NEW_SETTING"]);
    }

    [Fact]
    public async Task Recreate_with_a_broken_recipe_changes_nothing()
    {
        var svc = Service();
        var bottle = await svc.CreateAsync("ow", "overwatch-steam");
        File.WriteAllText(Path.Combine(bottle.Layout.Prefix, "precious.txt"), "x");
        File.WriteAllText(Path.Combine(Recipes, "overwatch-steam.yml"), "name: x\nuses:\n  - recipe: gone\n");

        await Assert.ThrowsAsync<BottleException>(() => svc.RecreateAsync("ow"));
        Assert.True(File.Exists(Path.Combine(bottle.Layout.Prefix, "precious.txt")));
    }
}

public class MissingRuntimeTests : BottleTestBase
{
    [Fact]
    public async Task A_recipe_whose_runtime_isnt_imported_waits_instead_of_pretending_to_be_ready()
    {
        RemoveRuntime("d3dmetal", "4.0-beta3");
        var b = await Service().CreateAsync("ow", "overwatch-steam");
        Assert.Equal(BottleStatus.NeedsRuntime, b.Status);
        Assert.Empty(Wine.Commands);   // nothing ran: no half-made prefix
        Assert.Contains("gamey runtime get d3dmetal --version 4.0-beta3", File.ReadAllText(b.Layout.InitLog));
    }

    [Fact]
    public async Task After_the_import_the_bottle_can_be_initialized()
    {
        RemoveRuntime("d3dmetal", "4.0-beta3");
        var svc = Service();
        await svc.CreateAsync("ow", "overwatch-steam");
        ImportRuntime("d3dmetal", "4.0-beta3");
        Assert.Equal(BottleStatus.Ready, (await svc.InitializeAsync("ow")).Status);
    }
}
