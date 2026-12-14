using Gamey.Core.Bottles;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

/// <summary>A Windows program a feature builds (<c>native: output: exe</c>) and the placeholders that name it.</summary>
public class NativeExeTests
{
    private static readonly NativeRef Steam = new() { Name = "steam", Feature = "steam-stand-in", Sha256 = new string('a', 64), Output = "exe", File = "steam.exe" };

    [Fact]
    public void A_windows_program_keeps_the_exact_file_name_inside_its_own_folder()
    {
        var path = new NativeBuilder("/home/g").PathFor(Steam);

        Assert.Equal("/home/g/tools/native/steam-aaaaaaaaaaaa/steam.exe", path);
    }

    [Fact]
    public void A_mac_library_keeps_its_old_path()
    {
        var lib = new NativeRef { Name = "shim", Sha256 = new string('b', 64) };

        Assert.Equal("/home/g/tools/native/shim-bbbbbbbbbbbb.dylib", new NativeBuilder("/home/g").PathFor(lib));
    }

    [Fact]
    public void The_windows_path_goes_through_the_Z_drive()
    {
        Assert.Equal(@"Z:\home\g\tools\native\steam-aaaaaaaaaaaa\steam.exe", new NativeBuilder("/home/g").WindowsPathFor(Steam));
    }

    [Fact]
    public void Native_win_expands_only_for_a_windows_program()
    {
        var layout = new BottleLayout("/b");
        var lib = new NativeRef { Name = "shim", Sha256 = new string('b', 64) };

        var both = Placeholders.Expand("{native-win:steam} {native-win:shim}", layout, "/w/bin/wine", "/home/g", [], [Steam, lib]);

        Assert.Equal(@"Z:\home\g\tools\native\steam-aaaaaaaaaaaa\steam.exe {native-win:shim}", both);
    }

    [Fact]
    public void An_installed_program_is_copied_into_the_prefix_and_only_when_it_changed()
    {
        var home = Directory.CreateTempSubdirectory("gamey-home").FullName;
        var bottle = Directory.CreateTempSubdirectory("gamey-bottle").FullName;
        try
        {
            var native = new NativeRef { Name = "steam", Sha256 = new string('c', 64), Output = "exe", File = "steam.exe", Install = @"C:\windows\system32" };
            var built = new NativeBuilder(home).PathFor(native);
            Directory.CreateDirectory(Path.GetDirectoryName(built)!);
            File.WriteAllBytes(built, [1, 2, 3]);
            var settings = new BottleSettings { Native = { native } };
            var layout = new BottleLayout(bottle);

            var first = RecipeFiles.Apply(layout, settings, "/w/bin/wine", home);
            var again = RecipeFiles.Apply(layout, settings, "/w/bin/wine", home);
            File.WriteAllBytes(built, [9, 9]);
            var changed = RecipeFiles.Apply(layout, settings, "/w/bin/wine", home);

            var dest = Path.Combine(layout.Prefix, "drive_c", "windows", "system32", "steam.exe");
            Assert.Equal([dest], first);
            Assert.Empty(again);
            Assert.Equal([dest], changed);
            Assert.Equal(new byte[] { 9, 9 }, File.ReadAllBytes(dest));
        }
        finally { Directory.Delete(home, true); Directory.Delete(bottle, true); }
    }

    [Fact]
    public void A_program_without_install_stays_where_it_was_built()
    {
        var home = Directory.CreateTempSubdirectory("gamey-home").FullName;
        var bottle = Directory.CreateTempSubdirectory("gamey-bottle").FullName;
        try
        {
            var native = new NativeRef { Name = "steam", Sha256 = new string('d', 64), Output = "exe", File = "steam.exe" };
            var built = new NativeBuilder(home).PathFor(native);
            Directory.CreateDirectory(Path.GetDirectoryName(built)!);
            File.WriteAllBytes(built, [1]);

            Assert.Empty(RecipeFiles.Apply(new BottleLayout(bottle), new BottleSettings { Native = { native } }, "/w/bin/wine", home));
        }
        finally { Directory.Delete(home, true); Directory.Delete(bottle, true); }
    }
}
