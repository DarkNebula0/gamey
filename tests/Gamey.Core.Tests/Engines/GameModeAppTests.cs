using Gamey.Core.Engines;
using Gamey.Core.Util;
using Xunit;

namespace Gamey.Core.Tests.Engines;

/// <summary>The Game Mode app bundle ntdll starts WINE_GAME_MODE programs from.</summary>
public class GameModeAppTests
{
    [Fact]
    public void Programs_and_bundle_paths()
    {
        Assert.Empty(GameModeApp.Programs(""));
        Assert.Empty(GameModeApp.Programs(null));
        Assert.Equal(["Overwatch.exe", "Diablo IV.exe"], GameModeApp.Programs("Overwatch.exe, Diablo IV.exe"));
        Assert.Equal(Path.Combine("/e", "lib/wine/game-mode", "Overwatch.app"), GameModeApp.BundleFor("/e", "Overwatch.exe"));
        Assert.Equal(Path.Combine("/e", "lib/wine/game-mode", "Overwatch.app"), GameModeApp.BundleFor("/e", @"C:\Games\Overwatch.EXE"));
    }

    [Fact]
    public void New_uuid_is_stable_version_5_and_differs_from_the_loaders()
    {
        var old = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        var a = GameModeApp.NewUuid(old, "dev.gamey.game.overwatch");
        Assert.Equal(a, GameModeApp.NewUuid(old, "dev.gamey.game.overwatch"));
        Assert.NotEqual(old, a);
        Assert.Equal(0x50, a[6] & 0xf0);
        Assert.Equal(0x80, a[8] & 0xc0);
    }

    /// <summary>A real (tiny) x86_64 loader stand-in with an embedded Info.plist, as Wine's loader has.</summary>
    [Fact]
    public async Task Makes_a_signed_game_bundle_that_differs_from_the_loader_only_in_its_uuid()
    {
        if (!OperatingSystem.IsMacOS() || !File.Exists("/usr/bin/clang")) return;
        var engine = Directory.CreateTempSubdirectory("gamey-gamemode-").FullName;
        try
        {
            var loaderDir = Path.Combine(engine, "lib/wine/x86_64-unix");
            Directory.CreateDirectory(loaderDir);
            var src = Path.Combine(engine, "main.c");
            var plist = Path.Combine(engine, "Info.plist");
            await File.WriteAllTextAsync(src, "int main(void){return 0;}\n");
            await File.WriteAllTextAsync(plist, """
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0"><dict>
                <key>CFBundleExecutable</key><string>wineloader</string><!-- a comment as in CrossOver's -->
                <key>CFBundleIdentifier</key><string>com.codeweavers.CrossOver.wineloader</string>
                <key>NSPrincipalClass</key><string>WineApplication</string>
                </dict></plist>
                """);
            var loader = Path.Combine(loaderDir, "wine");
            var cc = await Proc.RunAsync("/usr/bin/clang", ["-arch", "x86_64", "-o", loader, src, "-Wl,-sectcreate,__TEXT,__info_plist," + plist]);
            if (!cc.Ok) return;   // no x86_64 SDK: nothing to test against

            var made = await GameModeApp.EnsureAsync(engine, ["Overwatch.exe"]);
            var bundle = Assert.Single(made);
            Assert.True(GameModeApp.Exists(engine, "Overwatch.exe"));
            Assert.Empty(await GameModeApp.EnsureAsync(engine, ["Overwatch.exe"]));   // once only

            var info = await Proc.RunAsync("/usr/bin/plutil", ["-convert", "json", "-o", "-", Path.Combine(bundle, "Contents/Info.plist")]);
            Assert.Contains("\"CFBundleIdentifier\":\"dev.gamey.game.overwatch\"", info.Stdout);
            Assert.Contains("\"LSSupportsGameMode\":true", info.Stdout);
            Assert.Contains("\"LSApplicationCategoryType\":\"public.app-category.action-games\"", info.Stdout);
            Assert.Contains("\"CFBundleExecutable\":\"wine\"", info.Stdout);
            Assert.Contains("\"NSPrincipalClass\":\"WineApplication\"", info.Stdout);   // the loader's own keys stay

            Assert.True((await Proc.RunAsync("/usr/bin/codesign", ["--verify", "--strict", "--deep", bundle])).Ok);
            var sig = await Proc.RunAsync("/usr/bin/codesign", ["-dvv", bundle]);
            Assert.DoesNotContain("runtime", sig.Stderr.Split('\n').First(l => l.StartsWith("CodeDirectory")));   // DYLD_* must survive

            var a = await File.ReadAllBytesAsync(loader);
            var b = GameModeApp.WithUuid(await File.ReadAllBytesAsync(Path.Combine(bundle, "Contents/MacOS/wine")), GameModeApp.Uuid(a));
            Assert.NotEqual(GameModeApp.Uuid(a), GameModeApp.Uuid(await File.ReadAllBytesAsync(Path.Combine(bundle, "Contents/MacOS/wine"))));
            Assert.Equal(GameModeApp.EmbeddedInfoPlist(a), GameModeApp.EmbeddedInfoPlist(b));
        }
        finally { Directory.Delete(engine, true); }
    }
}
