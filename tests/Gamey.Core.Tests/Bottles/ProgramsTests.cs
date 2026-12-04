using System.Text;
using Gamey.Core.Bottles;
using Gamey.Core.Programs;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

public class LnkParserTests
{
    /// <summary>A minimal shell link as Wine/Windows write it: header, LinkInfo with the local path, then the string data.</summary>
    public static byte[] Lnk(string? target, string? args = null, string? dir = null, bool unicode = true, bool unicodeInfo = false)
    {
        var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        uint flags = (target is null ? 0u : 2u) | (dir is null ? 0u : 16u) | (args is null ? 0u : 32u) | (unicode ? 128u : 0u);
        w.Write(0x4Cu); w.Write(new byte[16]); w.Write(flags); w.Write(new byte[0x4C - 0x18]);
        if (target is not null)
        {
            var ansi = Encoding.Latin1.GetBytes(target + "\0");
            var uni = Encoding.Unicode.GetBytes(target + "\0");
            var header = unicodeInfo ? 0x24 : 0x1C;
            var volume = new byte[] { 0x11, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 0x10, 0, 0, 0, 0 };   // not read by the parser
            var volOff = header; var localOff = volOff + volume.Length; var suffixOff = localOff + ansi.Length;
            var uniOff = suffixOff + 1;
            var size = (unicodeInfo ? uniOff + uni.Length + 2 : suffixOff + 1);
            w.Write((uint)size); w.Write((uint)header); w.Write(1u); w.Write((uint)volOff); w.Write((uint)localOff); w.Write(0u); w.Write((uint)suffixOff);
            if (unicodeInfo) { w.Write((uint)uniOff); w.Write(0u); }
            w.Write(volume); w.Write(ansi); w.Write((byte)0);
            if (unicodeInfo) { w.Write(uni); w.Write((ushort)0); }
        }
        void Str(string? s) { if (s is null) return; w.Write((ushort)s.Length); w.Write(unicode ? Encoding.Unicode.GetBytes(s) : Encoding.Latin1.GetBytes(s)); }
        Str(dir); Str(args);
        return ms.ToArray();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Reads_target_arguments_and_folder(bool unicode, bool unicodeInfo)
    {
        var info = LnkParser.TryParse(Lnk(@"C:\Program Files (x86)\Battle.net\Battle.net.exe", "--lang=enUS", @"C:\Program Files (x86)\Battle.net", unicode, unicodeInfo))!;
        Assert.Equal(@"C:\Program Files (x86)\Battle.net\Battle.net.exe", info.Target);
        Assert.Equal("--lang=enUS", info.Arguments);
        Assert.Equal(@"C:\Program Files (x86)\Battle.net", info.WorkingDir);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 1, 2, 3 })]
    public void Garbage_gives_null_not_an_exception(byte[] data) => Assert.Null(LnkParser.TryParse(data));

    [Fact]
    public void A_truncated_file_gives_null()
    {
        var good = Lnk(@"C:\a.exe", "x", @"C:\", true);
        Assert.Null(LnkParser.TryParse(good[..(good.Length - 6)]));
    }

    [Fact]
    public void A_link_without_a_readable_target_has_none()
        => Assert.Null(LnkParser.TryParse(Lnk(null, "x"))?.Target);
}

public class ProgramScannerTests : IDisposable
{
    private readonly string _prefix = Directory.CreateTempSubdirectory("gamey-prefix").FullName;
    public void Dispose() => Directory.Delete(_prefix, true);
    private string C(string rel) => Path.Combine(_prefix, "drive_c", rel);
    private void File_(string rel, byte[]? data = null) { var p = C(rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, data ?? [0]); }
    private void Link(string rel, string target, string? args = null) => File_(rel, LnkParserTests.Lnk(target, args));

    [Fact]
    public void Start_menu_shortcuts_give_names_and_arguments()
    {
        File_(@"Program Files (x86)/Battle.net/Battle.net.exe");
        Link(@"ProgramData/Microsoft/Windows/Start Menu/Programs/Battle.net/Battle.net.lnk", @"C:\Program Files (x86)\Battle.net\Battle.net.exe", "--lang=enUS");
        var p = Assert.Single(ProgramScanner.Scan(_prefix));
        Assert.Equal("Battle.net", p.Name);
        Assert.Equal(@"C:\Program Files (x86)\Battle.net\Battle.net.exe", p.WindowsPath);
        Assert.Equal("--lang=enUS", p.Arguments);
        Assert.Equal("Start menu", p.Source);
    }

    [Fact]
    public void A_shortcut_and_the_exe_it_points_at_appear_once()
    {
        File_(@"Program Files/Game/game.exe");
        Link(@"ProgramData/Microsoft/Windows/Start Menu/Programs/Game.lnk", @"C:\Program Files\Game\game.exe");
        Link(@"users/Public/Desktop/Game.lnk", @"C:\Program Files\Game\game.exe");
        Assert.Single(ProgramScanner.Scan(_prefix));
    }

    [Fact]
    public void Exes_without_a_shortcut_are_found_in_program_files_but_helpers_and_wine_defaults_are_not()
    {
        File_(@"Program Files/Game/game.exe");
        File_(@"Program Files/Game/unins000.exe");
        File_(@"Program Files/Game/CrashReporter.exe");
        File_(@"Program Files (x86)/Game2/bin/launcher.exe");
        File_(@"Program Files/Internet Explorer/iexplore.exe");
        File_(@"Program Files/Windows NT/Accessories/wordpad.exe");
        var found = ProgramScanner.Scan(_prefix);
        Assert.Equal(new[] { "game", "launcher" }, found.Select(f => f.Name).OrderBy(x => x));
        Assert.All(found, f => Assert.Equal("Program Files", f.Source));
        Assert.Contains(found, f => f.WindowsPath == @"C:\Program Files\Game\game.exe");
    }

    [Fact]
    public void A_shortcut_to_something_missing_or_to_a_wine_default_is_skipped()
    {
        Link(@"ProgramData/Microsoft/Windows/Start Menu/Programs/Gone.lnk", @"C:\Program Files\Gone\gone.exe");
        File_(@"Program Files/Internet Explorer/iexplore.exe");
        Link(@"ProgramData/Microsoft/Windows/Start Menu/Programs/IE.lnk", @"C:\Program Files\Internet Explorer\iexplore.exe");
        File_(@"ProgramData/Microsoft/Windows/Start Menu/Programs/broken.lnk", [1, 2, 3]);
        Assert.Empty(ProgramScanner.Scan(_prefix));
    }

    [Fact]
    public void Windows_paths_map_to_the_prefix_whatever_the_letter_case()
    {
        File_(@"Program Files/Game/Game.exe");
        Assert.Equal(C("Program Files/Game/Game.exe"), ProgramScanner.ToUnixPath(_prefix, @"c:\program files\GAME\game.exe"));
        Assert.Null(ProgramScanner.ToUnixPath(_prefix, @"C:\nope\x.exe"));
        Assert.Equal(@"C:\Program Files\Game\Game.exe", ProgramScanner.ToWindowsPath(C(""), C("Program Files/Game/Game.exe")));
    }

    [Fact]
    public void An_empty_prefix_finds_nothing() => Assert.Empty(ProgramScanner.Scan(_prefix));

    [Theory]
    [InlineData("--a --b=1", new[] { "--a", "--b=1" })]
    [InlineData("--exec=\"launch Pro\" x", new[] { "--exec=launch Pro", "x" })]
    [InlineData("", new string[0])]
    public void Arguments_split_on_spaces_but_keep_quoted_parts(string text, string[] expected) =>
        Assert.Equal(expected, ArgumentSplitter.Split(text));
}

public class ProgramListTests : BottleTestBase
{
    [Fact]
    public async Task The_list_starts_with_the_recipes_entry_then_pins_then_installed_and_has_no_duplicates()
    {
        var bottle = await Service().CreateAsync("bnet", "overwatch-battlenet");
        var exe = Path.Combine(bottle.Layout.Prefix, "drive_c", "Program Files (x86)", "Battle.net", "Battle.net.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!); File.WriteAllText(exe, "");
        var tool = Path.Combine(bottle.Layout.Prefix, "drive_c", "Program Files", "Tool", "tool.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(tool)!); File.WriteAllText(tool, "");

        Service().Pin("bnet", "My tool", @"C:\Program Files\Tool\tool.exe", "-x");
        var list = Service().ProgramsOf("bnet");
        Assert.Equal(new[] { "Recipe", "Pinned", "Program Files" }, list.Select(e => e.Source).Take(3));   // tool.exe is pinned, so it isn't listed again
        Assert.Equal("Battle.net", list[0].Name);
        Assert.Equal("--exec=launch Pro", list[0].ArgumentList[^1]);                // the recipe's argument with a space stays one argument
        Assert.True(list[1].Pinned);
        Assert.Equal(new[] { "-x" }, list[1].ArgumentList);
        Assert.Equal(list.Count, list.Select(e => e.Path + "|" + e.Arguments).Distinct().Count());
    }

    [Fact]
    public async Task Pins_are_kept_when_the_bottle_is_recreated_and_can_be_removed()
    {
        await Service().CreateAsync("bnet", "overwatch-battlenet");
        Service().Pin("bnet", "Tool", @"C:\t.exe");
        await Service().RecreateAsync("bnet");
        Assert.Equal("Tool", Assert.Single(Service().Get("bnet").Config.Programs).Name);
        Assert.True(Service().Unpin("bnet", "tool"));
        Assert.False(Service().Unpin("bnet", "tool"));
        Assert.Empty(Service().Get("bnet").Config.Programs);
    }

    [Fact]
    public async Task Pinning_again_under_the_same_name_replaces_it()
    {
        await Service().CreateAsync("bnet", "overwatch-battlenet");
        Service().Pin("bnet", "Tool", @"C:\a.exe");
        Service().Pin("bnet", "TOOL", @"C:\b.exe");
        Assert.Equal(@"C:\b.exe", Assert.Single(Service().Get("bnet").Config.Programs).Path);
        Assert.Throws<BottleException>(() => Service().Pin("bnet", " ", @"C:\a.exe"));
    }

    [Fact]
    public async Task A_program_can_be_found_by_number_or_name_and_started_with_its_own_arguments()
    {
        await Service().CreateAsync("bnet", "overwatch-battlenet");
        Service().Pin("bnet", "Tool", @"C:\Tools\t.exe", "--a b");
        var byName = Service().FindProgram("bnet", "tool");
        Assert.Equal(byName, Service().FindProgram("bnet", "2"));
        Wine.Commands.Clear();
        await Service().StartEntryAsync("bnet", byName);
        Assert.Equal(new[] { @"C:\Tools\t.exe", "--a", "b" }, Assert.Single(Wine.Commands).Args);
        Assert.Throws<BottleException>(() => Service().FindProgram("bnet", "nope"));
    }

    [Fact]
    public void A_mac_file_becomes_a_Z_drive_path() =>
        Assert.Equal(@"Z:\Users\me\Downloads\x.exe", BottleService.WindowsPathOf("/Users/me/Downloads/x.exe"));
}
