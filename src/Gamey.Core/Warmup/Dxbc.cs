using System.Buffers.Binary;
using System.Text;

namespace Gamey.Core.Warmup;

public enum DxbcStage { Unknown, Fragment, Vertex, Geometry, Hull, Domain, Compute }

/// <summary>Reads the few things the warm-up needs from a DirectX bytecode container: the shader stage, the input signature and the hash the shim uses.</summary>
public static class Dxbc
{
    /// <summary>FNV-1a, 64 bit: the same function as the D3DMetal shim, so a shader found in the game's assets and one the game creates get the same name.</summary>
    public static ulong Hash(ReadOnlySpan<byte> code)
    {
        var h = 1469598103934665603UL;
        foreach (var b in code) h = (h ^ b) * 1099511628211UL;
        return h == 0 ? 1 : h;
    }

    public static string HashText(ReadOnlySpan<byte> code) => Hash(code).ToString("x16");

    private static bool TryChunk(ReadOnlySpan<byte> b, Func<uint, bool> wanted, out int offset, out uint tag)
    {
        offset = 0; tag = 0;
        if (b.Length < 32 || b[0] != 'D' || b[1] != 'X' || b[2] != 'B' || b[3] != 'C') return false;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(b[28..]);
        for (var i = 0; i < count && 32 + 4 * i + 4 <= b.Length; i++)
        {
            var off = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(32 + 4 * i)..]);
            if (off < 0 || off + 8 > b.Length) continue;
            var t = BinaryPrimitives.ReadUInt32LittleEndian(b[off..]);
            if (wanted(t)) { offset = off; tag = t; return true; }
        }
        return false;
    }

    private static uint Tag(string s) => BinaryPrimitives.ReadUInt32LittleEndian(Encoding.ASCII.GetBytes(s));

    /// <summary>The stage is the shader type in the version token of the program chunk (the high 16 bits).</summary>
    public static DxbcStage StageOf(ReadOnlySpan<byte> b)
    {
        uint shdr = Tag("SHDR"), shex = Tag("SHEX");
        if (!TryChunk(b, t => t == shdr || t == shex, out var off, out _) || off + 12 > b.Length) return DxbcStage.Unknown;
        return (BinaryPrimitives.ReadUInt32LittleEndian(b[(off + 8)..]) >> 16) switch
        {
            0 => DxbcStage.Fragment, 1 => DxbcStage.Vertex, 2 => DxbcStage.Geometry, 3 => DxbcStage.Hull, 4 => DxbcStage.Domain, 5 => DxbcStage.Compute, _ => DxbcStage.Unknown,
        };
    }

    /// <summary>
    /// The vertex inputs as text (sorted "SEMANTIC index:components" joined by '|'), or "" when there are none. Shaders with
    /// the same text are fed by the same kind of mesh, which is how a vertex layout seen in play is passed on to shaders not played yet.
    /// </summary>
    public static string InputSignature(ReadOnlySpan<byte> b)
    {
        uint isgn = Tag("ISGN"), isg1 = Tag("ISG1");
        if (!TryChunk(b, t => t == isgn || t == isg1, out var off, out var tag) || off + 16 > b.Length) return "";
        var basePos = off + 8;
        var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[basePos..]);
        var wide = tag == isg1;
        var stride = wide ? 32 : 24;
        var items = new List<string>();
        for (var e = 0; e < count; e++)
        {
            var o = basePos + 8 + stride * e + (wide ? 4 : 0);
            if (o + 21 > b.Length) break;
            var nameAt = basePos + (int)BinaryPrimitives.ReadUInt32LittleEndian(b[o..]);
            var index = BinaryPrimitives.ReadUInt32LittleEndian(b[(o + 4)..]);
            var mask = b[o + 20] & 15;
            if (nameAt < 0 || nameAt >= b.Length) continue;
            var end = b[nameAt..].IndexOf((byte)0);
            var name = Encoding.ASCII.GetString(b.Slice(nameAt, end < 0 ? b.Length - nameAt : end));
            items.Add($"{name} {index}:{System.Numerics.BitOperations.PopCount((uint)mask)}");
        }
        items.Sort(StringComparer.Ordinal);
        return string.Join('|', items);
    }
}
