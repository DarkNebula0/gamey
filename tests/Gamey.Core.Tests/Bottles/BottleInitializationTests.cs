using System.Security.Cryptography;
using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

/// <summary>"Was the bottle initialized the way the recipe says?"</summary>
public class BottleInitializationTests : BottleTestBase
{
    [Fact]
    public async Task Create_builds_the_expected_bottle_from_the_recipe()
    {
        var bottle = await Service().CreateAsync("Overwatch Steam", "overwatch-steam");

        // folder layout
        var root = Path.Combine(Home, "bottles", "overwatch-steam");
        Assert.Equal(root, bottle.Layout.Root);
        foreach (var dir in new[] { "prefix", "mods", "snapshots", "logs", "prefix/drive_c" })
            Assert.True(Directory.Exists(Path.Combine(root, dir)), dir);
        foreach (var file in new[] { "bottle.yml", "bottle.lock.yml", "logs/init.log", "prefix/system.reg" })
            Assert.True(File.Exists(Path.Combine(root, file)), file);

        // bottle.yml – read back from disk, not from the returned object
        var onDisk = Assert.Single(Service().List());
        var c = onDisk.Config;
        Assert.Equal("Overwatch Steam", c.Name);
        Assert.Equal("overwatch-steam", c.Slug);
        Assert.Equal("overwatch-steam", c.Recipe);
        Assert.Equal(BottleStatus.Ready, c.Status);
        Assert.Equal("2026-12-02T12:00:00Z", c.Created);
        Assert.Null(c.Recreated);

        // the recipe's settings were saved in the bottle (inherited ones included)
        var s = c.Settings;
        Assert.Equal("cx-wine-26.3", s.Wine.Version);
        Assert.Equal("msync", s.Wine.Sync);
        Assert.Equal("64-bit", s.Wine.Architecture);
        Assert.Equal("Windows 10", s.Wine.WindowsVersion);
        Assert.Equal(@"C:\Program Files (x86)\Steam\steam.exe", s.Launch.Program);
        Assert.Equal("-applaunch 2357570", s.Launch.Arguments);
        Assert.Equal("1", s.Environment["MTL_HUD_ENABLED"]);
        Assert.Empty(s.DllOverrides);                                      // D3DMetal is chosen by the engine, not by DLL overrides
        Assert.Equal("cx-wine-26.3", s.Engine);
        Assert.Matches("^[a-f0-9]{64}$", s.EngineFingerprint);
        Assert.Equal(new[] { "steam-client", "game-arguments", "dbghelp-dwarf-fix", "metal", "rosetta-compat", "raw-mouse", "game-mode", "smooth-registry-save", "object-directory-fix", "macos-tts", "command-q" }, s.Features.Select(f => f.Name));
        Assert.Equal(new[] { "wine-kernelbase-append-game-arguments", "wine-dbghelp-dwarf-div", "wine-v1-canvas", "wine-mouselook", "wine-ntdll-syscall-log", "wine-server-registry-save", "wine-portable-directory-boolean", "wine-msttsengine-macos", "wine-sapi-voice-status", "wine-winemac-command-q" }, s.Patches.Select(p => p.Name));
        Assert.Equal("SteamSetup.exe", Assert.Single(s.Installs).File);   // the one shared Steam is installed by the first Steam bottle
        var rt = Assert.Single(s.Runtimes);
        Assert.Equal(("d3dmetal", "4.0-beta4"), (rt.Name, rt.Version));
        Assert.Equal(new[] { "slim" }, rt.Options);
    }

    [Fact]
    public async Task Lock_file_records_exactly_what_the_bottle_was_built_from()
    {
        var bottle = await Service().CreateAsync("ow", "overwatch-steam");
        var l = Service().Get("ow").Lock!;

        Assert.Equal("overwatch-steam", l.Recipe);
        Assert.Equal(FakeWineProgram, l.WineProgram);
        Assert.Equal("overwatch-steam.yml", l.Files[0].Path);
        foreach (var expected in new[] { "overwatch-base.yml", "features/metal.yml", "features/raw-mouse.yml", "runtimes/d3dmetal.yml",
                                         "patches/wine-mouselook.yml", "engines/cx-wine-26.3.yml" })
            Assert.Contains(expected, l.Files.Select(f => f.Path));
        Assert.Equal("cx-wine-26.3", l.Engine);
        Assert.Equal(Service().Get("ow").Config.Settings.EngineFingerprint, l.EngineFingerprint);
        var recipe = Path.Combine(Recipes, "overwatch-steam.yml");
        var resolved = new RecipeResolver(Recipes).Resolve(File.ReadAllText(recipe), recipe);
        Assert.Equal(resolved.Patches.Select(p => p.Name), l.Patches.Select(p => p.Name));   // every patch, in build order
        Assert.Contains("wine-mouselook", l.Patches.Select(p => p.Name));
        foreach (var f in l.Files)
        {
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(Recipes, f.Path)))).ToLowerInvariant();
            Assert.Equal(hash, f.Sha256);
        }
        Assert.Equal("d3dmetal", Assert.Single(l.Runtimes).Name);
    }

    /// <summary>Makes the copied recipes start from metal 1.0, whatever version the repository is at.</summary>
    private void MetalIsLockedAtOne()
    {
        var feature = Path.Combine(Recipes, "features", "metal.yml");
        File.WriteAllText(feature, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(feature), @"(?m)^version: .*$", "version: 1"));
        var lockPath = Path.Combine(Recipes, "locks", "overwatch-steam.yml");
        File.WriteAllText(lockPath, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(lockPath), @"(feature: metal\n\s+version: ).*", "${1}1"));
    }

    [Fact]
    public async Task A_newer_feature_file_changes_nothing_while_the_setups_lock_names_the_old_version()
    {
        MetalIsLockedAtOne();
        await Service().CreateAsync("ow", "overwatch-steam");
        Assert.Equal("1.0", Service().Get("ow").Lock!.Features.Single(f => f.Name == "metal").Version);

        var features = Path.Combine(Recipes, "features");
        File.Copy(Path.Combine(features, "metal.yml"), Path.Combine(features, "metal@1.0.yml"));
        File.WriteAllText(Path.Combine(features, "metal.yml"), File.ReadAllText(Path.Combine(features, "metal.yml")).Replace("version: 1\n", "version: 1.1\n"));

        var refreshed = await Service().RefreshAsync("ow");
        Assert.Equal("1.0", refreshed.Bottle.Lock!.Features.Single(f => f.Name == "metal").Version);
        Assert.DoesNotContain(refreshed.Changes, c => c.Contains("feature metal"));

        // the lock moves (what `gamey recipe bump` does): the next refresh follows it
        var lockPath = Path.Combine(Recipes, "locks", "overwatch-steam.yml");
        var text = File.ReadAllText(lockPath);
        var i = text.IndexOf("feature: metal\n", StringComparison.Ordinal);
        var j = text.IndexOf("hash:", i, StringComparison.Ordinal);
        File.WriteAllText(lockPath, text[..i] + text[i..j].Replace("version: 1\n", "version: 1.1\n") + text[j..]);
        var moved = await Service().RefreshAsync("ow");
        Assert.Equal("1.1", moved.Bottle.Lock!.Features.Single(f => f.Name == "metal").Version);
        Assert.Contains("feature metal 1.0 → 1.1", moved.Changes);
    }

    [Fact]
    public async Task Refreshing_a_bottle_locked_before_feature_versions_names_the_versions_it_gets()
    {
        MetalIsLockedAtOne();
        await Service().CreateAsync("ow", "overwatch-steam");
        var features = Path.Combine(Recipes, "features");
        File.Copy(Path.Combine(features, "metal.yml"), Path.Combine(features, "metal@1.0.yml"));
        File.WriteAllText(Path.Combine(features, "metal.yml"), File.ReadAllText(Path.Combine(features, "metal.yml")).Replace("version: 1\n", "version: 2\n"));

        // an old bottle.lock.yml: no features list
        var lockFile = Path.Combine(Home, "bottles", "ow", "bottle.lock.yml");
        var lines = File.ReadAllLines(lockFile).ToList();
        var start = lines.IndexOf("features:");
        var end = lines.FindIndex(start + 1, l => l.Length > 0 && !l.StartsWith(' ') && !l.StartsWith('-'));
        lines.RemoveRange(start, end - start);
        File.WriteAllLines(lockFile, lines);
        Assert.Empty(Service().Get("ow").Lock!.Features);

        var r = await Service().RefreshAsync("ow");
        Assert.Contains(r.Changes, c => c.StartsWith("feature metal is now 1.0") && c.Contains("others: 2.0"));   // the setup's lock still names 1.0
        Assert.DoesNotContain(r.Changes, c => c.StartsWith("feature raw-mouse"));                                  // only one version: nothing to say
        Assert.DoesNotContain((await Service().RefreshAsync("ow")).Changes, c => c.StartsWith("feature "));        // recorded now
    }

    [Fact]
    public async Task Engine_bottle_uses_the_features_settings_when_wine_starts()
    {
        var bottle = await Service().CreateAsync("ow", "overwatch-steam");
        var env = Wine.Commands[0].Env;
        Assert.Equal("d3dmetal", env["CX_GRAPHICS_BACKEND"]);              // feature: metal
        Assert.Equal("1", env["MTL_HUD_ENABLED"]);                          // feature: metal, option hud
        Assert.Equal("1", env["ROSETTA_ADVERTISE_AVX"]);                    // feature: rosetta-compat
        Assert.Equal("Overwatch.exe", env["WINEMAC_MOUSELOOK"]);            // feature: raw-mouse
        Assert.Equal("Overwatch.exe", env["WINE_GAME_MODE"]);               // feature: game-mode
        Assert.Equal("mscoree,mshtml=", env["WINEDLLOVERRIDES"]);           // only the Mono/Gecko prompt switch-off: no graphics overrides
        Assert.False(env.ContainsKey("WINEMAC_RAW_SOURCE"));                // option high-precision not chosen
    }

    [Fact]
    public async Task Registry_values_are_written_with_reg_add()
    {
        var bottle = await Service().CreateAsync("bnet", "overwatch-battlenet");
        var reg = Assert.Single(Wine.Commands, c => c.Args[0] == "reg" && c.Args[2].EndsWith("Mac Driver"));
        Assert.Equal(new[] { "reg", "add", @"HKCU\Software\Wine\Mac Driver", "/v", "RetinaMode", "/t", "REG_SZ", "/d", "Y", "/f" }, reg.Args);
        Assert.Equal(bottle.Layout.Prefix, reg.Env["WINEPREFIX"]);
        Assert.Equal("192:Battle.net-Setup.exe;Battle.net.exe;Battle.net Launcher.exe;BlizzardError.exe", Wine.Commands[0].Env["WINE_APP_DPI"]);
        Assert.Equal(new[] { "--disable-gpu-compositing", "--from-launcher", "--in-process-gpu", "--use-gl=angle", "--use-angle=swiftshader", "--exec=launch Pro" },
            bottle.Config.Settings.Launch.ArgumentList);
        Assert.Equal(@"C:\Program Files (x86)\Battle.net\Battle.net.exe", bottle.Config.Settings.Launch.Program);
    }

    [Fact]
    public async Task A_default_registry_value_is_written_with_ve()
    {
        WriteRecipe("reg-default", "name: Reg default\nregistry:\n  HKLM\\Software\\Microsoft\\Wow64\\x86:\n    \"(default)\": \"libwow64fex.dll\"\n");
        await Service().CreateAsync("regd", "reg-default");
        var reg = Assert.Single(Wine.Commands, c => c.Args[0] == "reg");
        Assert.Equal(new[] { "reg", "add", @"HKLM\Software\Microsoft\Wow64\x86", "/ve", "/t", "REG_SZ", "/d", "libwow64fex.dll", "/f" }, reg.Args);
    }

    [Fact]
    public async Task Registry_numbers_are_written_as_dwords_and_text_as_text()
    {
        WriteRecipe("reg-game", "name: Reg game\nregistry:\n  HKCU\\Software\\X:\n    Num: { dword: 2 }\n    Txt: \"2\"\n");
        var bottle = await Service().CreateAsync("regb", "reg-game");
        var regs = Wine.Commands.Where(c => c.Args[0] == "reg").Select(c => string.Join(' ', c.Args)).ToList();
        Assert.Contains(@"reg add HKCU\Software\X /v Num /t REG_DWORD /d 2 /f", regs);
        Assert.Contains(@"reg add HKCU\Software\X /v Txt /t REG_SZ /d 2 /f", regs);
        // and it survives bottle.yml: reload keeps the type, an old plain-string file still loads as text
        var again = Service().Get("regb").Config.Settings.Registry[@"HKCU\Software\X"];
        Assert.True(again["Num"].IsDword);
        Assert.False(again["Txt"].IsDword);
        var yaml = File.ReadAllText(Path.Combine(bottle.Layout.Root, "bottle.yml"));
        Assert.Contains("Num: {dword: 2}", yaml.Replace("{ dword", "{dword"));
        Assert.Contains("Txt: \"2\"", yaml);
    }

    [Fact]
    public async Task Dll_override_words_become_wine_syntax()
    {
        WriteRecipe("dll-game", "name: DLL game\ndll_overrides:\n  d3d12: native then builtin\n  dxgi: native then builtin\n");
        await Service().CreateAsync("dll", "dll-game");
        Assert.Equal("mscoree,mshtml=;d3d12=n,b;dxgi=n,b", Wine.Commands[0].Env["WINEDLLOVERRIDES"]);   // plus the init-only Mono/Gecko switch-off
    }

    [Fact]
    public async Task Wine_is_initialized_from_the_recipe_settings()
    {
        var bottle = await Service().CreateAsync("ow", "overwatch-steam");

        Assert.Equal(6, Wine.Commands.Count);   // wineboot, winecfg, the three shared-Steam registry values and the shared machine id
        var boot = Wine.Commands[0];
        Assert.Equal(FakeWineProgram, boot.Program);
        Assert.Equal(new[] { "wineboot", "--init" }, boot.Args);
        Assert.Equal(bottle.Layout.Prefix, boot.Env["WINEPREFIX"]);          // the bottle's own prefix
        Assert.Equal("win64", boot.Env["WINEARCH"]);                          // architecture: 64-bit
        Assert.Equal("1", boot.Env["WINEMSYNC"]);                             // sync: msync
        Assert.Equal("1", boot.Env["MTL_HUD_ENABLED"]);                       // environment from the d3dmetal "debug" option
        Assert.Equal(new[] { "winecfg", "-v", "win10" }, Wine.Commands[1].Args); // windows_version: Windows 10

        var log = File.ReadAllText(bottle.Layout.InitLog);
        Assert.Contains("wineboot --init", log);
        Assert.Contains("winecfg -v win10", log);
    }

    [Fact]
    public async Task Changing_the_recipe_changes_how_wine_is_initialized()
    {
        WriteRecipe("old-game", """
            name: Old game
            wine:
              architecture: 32-bit
              sync: esync
            """);   // no windows_version, no dll_overrides
        await Service().CreateAsync("old", "old-game");

        var boot = Assert.Single(Wine.Commands);                  // no winecfg without windows_version
        Assert.Equal("win32", boot.Env["WINEARCH"]);
        Assert.Equal("1", boot.Env["WINEESYNC"]);
        Assert.False(boot.Env.ContainsKey("WINEMSYNC"));
        Assert.Equal("mscoree,mshtml=", boot.Env["WINEDLLOVERRIDES"]);
    }

    [Fact]
    public async Task Same_inputs_give_identical_lock_files_and_edits_change_the_hash()
    {
        var svc = Service();
        var a = await svc.CreateAsync("a", "overwatch-steam");
        var b = await svc.CreateAsync("b", "overwatch-steam");
        Assert.Equal(File.ReadAllBytes(a.Layout.LockFile), File.ReadAllBytes(b.Layout.LockFile));

        File.AppendAllText(Path.Combine(Recipes, "overwatch-base.yml"), "\nenvironment:\n  EXTRA: \"1\"\n");
        var c = await svc.CreateAsync("c", "overwatch-steam");
        Assert.NotEqual(File.ReadAllText(a.Layout.LockFile), File.ReadAllText(c.Layout.LockFile));
        Assert.Equal("1", c.Config.Settings.Environment["EXTRA"]);
    }
}
