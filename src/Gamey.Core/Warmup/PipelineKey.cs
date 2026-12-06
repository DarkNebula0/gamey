namespace Gamey.Core.Warmup;

/// <summary>
/// One pipeline as D3DMetal keys it: the two shaders, the colour and depth formats bound, the blend state and the vertex
/// layout. This is the line format of the recorder (keys-*.tsv) and of the plan the helper replays:
/// vs, ps, "rt0,…,rt7,depth", blend (hex of D3D11_BLEND_DESC or "-"), layout ("NAME:index:format:slot:offset:class:step;…" or "-"), milliseconds seen.
/// </summary>
public sealed record PipelineKey(string Vs, string Ps, string Formats, string Blend, string Layout)
{
    public string ToLine(string milliseconds = "0") => string.Join('\t', Vs, Ps, Formats, Blend, Layout, milliseconds);

    public static PipelineKey? Parse(string line)
    {
        var p = line.TrimEnd('\r', '\n').Split('\t');
        if (p.Length < 5 || p[0].Length != 16 || p[1].Length != 16) return null;
        var formats = p[2];
        if (formats.Count(c => c == ',') == 7) formats += ",0";    // recorded before the depth format was kept
        return new PipelineKey(p[0], p[1], formats, p[3], p[4]);
    }
}
