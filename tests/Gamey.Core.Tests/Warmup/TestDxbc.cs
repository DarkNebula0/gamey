using System.Text;

namespace Gamey.Core.Tests.Warmup;

/// <summary>Builds tiny but valid DXBC containers: a program chunk with the shader type and, for vertex shaders, an input signature.</summary>
internal static class TestDxbc
{
    public static byte[] Build(int type, params (string Name, uint Index, byte Mask)[] inputs)
    {
        var chunks = new List<(string Tag, byte[] Data)> { ("SHEX", BitConverter.GetBytes((uint)(type << 16 | 0x50)).Concat(BitConverter.GetBytes(2u)).ToArray()) };
        if (inputs.Length > 0)
        {
            var names = new MemoryStream(); var table = new MemoryStream();
            var nameBase = 8 + 24 * inputs.Length;
            foreach (var (name, index, mask) in inputs)
            {
                table.Write(BitConverter.GetBytes((uint)(nameBase + names.Length)));
                table.Write(BitConverter.GetBytes(index));
                table.Write(new byte[8]);                       // system value, component type
                table.Write(BitConverter.GetBytes(0u));          // register
                table.Write([mask, mask, 0, 0]);
                names.Write(Encoding.ASCII.GetBytes(name + "\0"));
            }
            chunks.Add(("ISGN", BitConverter.GetBytes((uint)inputs.Length).Concat(BitConverter.GetBytes(8u)).Concat(table.ToArray()).Concat(names.ToArray()).ToArray()));
        }
        var header = 32 + 4 * chunks.Count;
        var body = new MemoryStream(); var offsets = new List<int>();
        foreach (var (tag, data) in chunks)
        {
            offsets.Add(header + (int)body.Length);
            body.Write(Encoding.ASCII.GetBytes(tag)); body.Write(BitConverter.GetBytes((uint)data.Length)); body.Write(data);
        }
        var all = new MemoryStream();
        all.Write(Encoding.ASCII.GetBytes("DXBC")); all.Write(new byte[16]); all.Write(BitConverter.GetBytes(1u));
        all.Write(BitConverter.GetBytes((uint)(header + body.Length))); all.Write(BitConverter.GetBytes((uint)chunks.Count));
        foreach (var o in offsets) all.Write(BitConverter.GetBytes((uint)o));
        all.Write(body.ToArray());
        return all.ToArray();
    }

    public static byte[] Vertex(params (string, uint, byte)[] inputs) => Build(1, inputs);
    public static byte[] Pixel(byte salt = 0) => Build(0).Concat(new[] { salt }).ToArray();
}
