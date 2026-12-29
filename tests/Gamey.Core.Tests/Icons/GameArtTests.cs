using System.Buffers.Binary;
using System.Text;
using Gamey.Core.Bottles;
using Gamey.Core.Icons;

namespace Gamey.Core.Tests.Icons;

public class GameArtTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-art").FullName;
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10, 1, 2, 3, 4], Bitmap = [40, 0, 0, 0, 9, 9, 9, 9, 9, 9, 9, 9];

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void The_largest_icon_of_a_program_is_read()
    {
        Assert.Equal(Png, ProgramIcon.Read(Program("a.exe", (32, Bitmap), (0, Png), (48, Bitmap))));   // 0 stands for 256

        var ico = ProgramIcon.Read(Program("b.exe", (16, Png), (48, Bitmap)))!;
        Assert.Equal([0, 0, 1, 0, 1, 0, 48, 48], ico[..8]);
        Assert.Equal((Bitmap.Length, 22), (BitConverter.ToInt32(ico, 14), BitConverter.ToInt32(ico, 18)));
        Assert.Equal(Bitmap, ico[22..]);
    }

    [Fact]
    public void Broken_files_give_no_icon()
    {
        var good = File.ReadAllBytes(Program("good.exe", (32, Png)));
        Assert.Null(ProgramIcon.Read(Path.Combine(_dir, "missing.exe")));
        Assert.Null(ProgramIcon.Read(Write("text.exe", "not a program"u8.ToArray())));
        for (var i = 0; i < good.Length; i += 3)
        {
            ProgramIcon.Read(Write("cut.exe", good[..i]));               // must not throw
            var bent = good.ToArray();
            bent[i] ^= 0xFF;
            ProgramIcon.Read(Write("bent.exe", bent));
        }
    }

    [Fact]
    public void An_icon_is_kept_once_it_was_found()
    {
        var (cache, game) = (Path.Combine(_dir, "cache"), Directory.CreateDirectory(Path.Combine(_dir, "game", "bin")).FullName);
        var folder = Path.GetDirectoryName(game)!;
        Assert.Null(GameArt.Icon(cache, "x", folder, "Game.exe"));
        File.Move(Program("p.exe", (32, Png)), Path.Combine(game, "game.EXE"));
        Assert.Null(GameArt.Icon(cache, "x", folder, "Game.exe", 0));    // not that deep
        Assert.Equal(Png, GameArt.Icon(cache, "x", folder, "Game.exe"));
        Directory.Delete(folder, true);
        Assert.Equal(Png, GameArt.Icon(cache, "x", folder, "Game.exe"));
    }

    [Fact]
    public void The_cover_is_the_one_steam_keeps()
    {
        var dir = Path.Combine(SharedSteam.Dir(_dir), "appcache", "librarycache", "730");
        Assert.Null(GameArt.Cover(_dir, "730"));
        var picture = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "abc")).FullName, "library_hero.jpg");
        File.WriteAllText(picture, "");
        Assert.Equal(picture, GameArt.Cover(_dir, "730"));
        Assert.Null(GameArt.Cover(_dir, "../librarycache/730"));
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>The smallest 64-bit Windows program that has icons: headers and one section with resources.</summary>
    private string Program(string name, params (byte Size, byte[] Picture)[] icons)
    {
        const int Rva = 0x1000, Raw = 0x200;
        var tree = new byte[4096];
        void U16(int at, int v) => BinaryPrimitives.WriteUInt16LittleEndian(tree.AsSpan(at), (ushort)v);
        void U32(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(tree.AsSpan(at), v);
        var free = 0;
        int Directory_(int count) { var at = free; free += 16 + count * 8; U16(at + 14, count); return at; }
        void Entry(int dir, int i, int id, int to, bool sub) { U32(dir + 16 + i * 8, (uint)id); U32(dir + 20 + i * 8, (uint)to | (sub ? 0x80000000 : 0)); }
        int Leaf(int length) { var at = free; free += 16; U32(at + 4, (uint)length); return at; }

        var group = new byte[6 + icons.Length * 14];
        group[2] = 1; group[4] = (byte)icons.Length;
        var root = Directory_(2);
        var pictures = Directory_(icons.Length);
        Entry(root, 0, 3, pictures, true);
        var data = new List<(int Leaf, byte[] Bytes)>();
        for (var i = 0; i < icons.Length; i++)
        {
            var language = Directory_(1);
            Entry(pictures, i, i + 1, language, true);
            var leaf = Leaf(icons[i].Picture.Length);
            Entry(language, 0, 1033, leaf, false);
            data.Add((leaf, icons[i].Picture));
            var e = group.AsSpan(6 + i * 14);
            e[0] = e[1] = icons[i].Size; e[4] = 1; e[6] = 32; e[8] = (byte)icons[i].Picture.Length; e[12] = (byte)(i + 1);
        }
        var groups = Directory_(1);
        Entry(root, 1, 14, groups, true);
        var groupLanguage = Directory_(1);
        Entry(groups, 0, 1, groupLanguage, true);
        var groupLeaf = Leaf(group.Length);
        Entry(groupLanguage, 0, 1033, groupLeaf, false);
        data.Add((groupLeaf, group));
        foreach (var (leaf, bytes) in data) { U32(leaf, (uint)(Rva + free)); bytes.CopyTo(tree, free); free += bytes.Length + 3 & ~3; }

        var file = new byte[Raw + 0x1000];
        void H16(int at, int v) => BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)v);
        void H32(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), v);
        "MZ"u8.CopyTo(file); H32(0x3C, 0x40); "PE\0\0"u8.CopyTo(file.AsSpan(0x40));
        H16(0x44, 0x8664); H16(0x46, 1); H16(0x54, 240); H16(0x56, 0x22);
        const int Optional = 0x58;
        H16(Optional, 0x20B); H32(Optional + 32, 0x1000); H32(Optional + 36, 0x200); H32(Optional + 56, 0x3000); H32(Optional + 60, Raw); H16(Optional + 68, 2); H32(Optional + 108, 16);
        H32(Optional + 112 + 2 * 8, Rva); H32(Optional + 116 + 2 * 8, (uint)free);
        const int Section = Optional + 240;
        Encoding.ASCII.GetBytes(".rsrc").CopyTo(file, Section);
        H32(Section + 8, 0x1000); H32(Section + 12, Rva); H32(Section + 16, 0x1000); H32(Section + 20, Raw); H32(Section + 36, 0x40000040);
        tree.CopyTo(file, Raw);
        return Write(name, file);
    }
}
