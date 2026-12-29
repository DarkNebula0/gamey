using System.Buffers.Binary;
using System.Reflection.PortableExecutable;

namespace Gamey.Core.Icons;

/// <summary>Reads the icon a Windows program shows in Explorer: the largest picture of its first icon.</summary>
public static class ProgramIcon
{
    private const int Icon = 3, IconGroup = 14;

    /// <summary>A PNG or an .ico with one picture; null when the file has no icon or isn't a Windows program.</summary>
    public static byte[]? Read(string exe)
    {
        try
        {
            using var pe = new PEReader(File.OpenRead(exe));
            if (pe.PEHeaders.PEHeader is not { ResourceTableDirectory: { Size: > 0 } table }) return null;
            var tree = pe.GetSectionData(table.RelativeVirtualAddress).GetContent().AsSpan();
            if (Find(pe, tree, IconGroup, null) is not { Length: >= 6 } group) return null;

            var best = ReadOnlySpan<byte>.Empty;
            for (var i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(4)); i++)
            {
                var entry = group.AsSpan(6 + i * 14, 14);
                if (best.IsEmpty || Rank(entry) > Rank(best)) best = entry;
            }
            if (best.IsEmpty || Find(pe, tree, Icon, BinaryPrimitives.ReadUInt16LittleEndian(best[12..])) is not { Length: > 8 } picture) return null;
            if (picture.AsSpan().StartsWith<byte>([0x89, 0x50, 0x4E, 0x47])) return picture;

            // An old-style bitmap has no file header of its own: wrap it as an .ico with this one picture.
            var ico = new byte[22 + picture.Length];
            ico[2] = ico[4] = 1;
            best[..8].CopyTo(ico.AsSpan(6));
            BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(14), picture.Length);
            BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(18), 22);
            picture.CopyTo(ico, 22);
            return ico;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException or InvalidOperationException or OverflowException) { return null; }
    }

    /// <summary>Bigger first, then more colours. A width of 0 means 256.</summary>
    private static int Rank(ReadOnlySpan<byte> entry) => (entry[0] == 0 ? 256 : entry[0]) * 100 + BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]);

    /// <summary>The first resource of a type, or the one with the given number. The tree is always type / name / language.</summary>
    private static byte[]? Find(PEReader pe, ReadOnlySpan<byte> tree, int type, int? id)
    {
        if (Child(tree, 0, type) is not { } names || Child(tree, names, id) is not { } languages || Child(tree, languages, null) is not { } data) return null;
        var rva = BinaryPrimitives.ReadInt32LittleEndian(tree[data..]);
        var size = BinaryPrimitives.ReadInt32LittleEndian(tree[(data + 4)..]);
        return size is <= 0 or > IconSource.MaxBytes ? null : pe.GetSectionData(rva).GetContent(0, size).ToArray();
    }

    private static int? Child(ReadOnlySpan<byte> tree, int directory, int? id)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(tree[(directory + 12)..]) + BinaryPrimitives.ReadUInt16LittleEndian(tree[(directory + 14)..]);
        for (var i = 0; i < count; i++)
        {
            var entry = tree.Slice(directory + 16 + i * 8, 8);
            if (id is null || BinaryPrimitives.ReadInt32LittleEndian(entry) == id) return BinaryPrimitives.ReadInt32LittleEndian(entry[4..]) & 0x7FFFFFFF;
        }
        return null;
    }
}
