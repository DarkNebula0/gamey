using System.Text.RegularExpressions;

namespace Gamey.Core.Diagnostics;

/// <summary>What the D3DMetal pipeline shim (feature d3dmetal-pso-fix) wrote for one process.</summary>
public sealed record PsoShimReport(
    string File, IReadOnlyList<string> Status, IReadOnlyDictionary<string, int> Cases,
    IReadOnlyDictionary<string, string> Examples, string? Summary)
{
    /// <summary>Distinct pipelines D3DMetal got a repaired copy of (option fix): lines with fixed=one or fixed=zero.</summary>
    public int Repaired { get; init; }
    /// <summary>What D3DMetal answered the game in CheckFeatureSupport ("caps" lines), with what the shim reported instead.</summary>
    public IReadOnlyList<string> Caps { get; init; } = [];
    /// <summary>Distinct compute shaders the game created.</summary>
    public int ComputeShaders { get; init; }
    /// <summary>Compute shaders worth a look: FSR names in the blob, a required wave size, or native 16-bit math.</summary>
    public IReadOnlyList<string> NotableCompute { get; init; } = [];
    /// <summary>Render sizes over time ("viewports" lines, every 2 s the most used sizes).</summary>
    public IReadOnlyList<string> Viewports { get; init; } = [];
    /// <summary>GPU timer lines ("queries": frequency, heaps, measured GPU times).</summary>
    public IReadOnlyList<string> Queries { get; init; } = [];
}

/// <summary>
/// Reads &lt;bottle&gt;/logs/d3dm-pso-&lt;pid&gt;.log. The shim logs each distinct pipeline once (pixel shader + blend state),
/// so the counts here are distinct pipelines, not draw calls. Cases: a = blending off but SRC1 factors set,
/// b = blending on with SRC1 but no SV_Target1 in the pixel shader, dual-ok = real dual-source, none = no SRC1 at all.
/// </summary>
public static partial class PsoShimLog
{
    [GeneratedRegex(@"\bcase=(\S+)")]
    private static partial Regex Case();

    [GeneratedRegex(@"\bfixed=(one|zero)\b")]
    private static partial Regex Fixed();

    public static IReadOnlyList<PsoShimReport> Read(string bottleRoot)
    {
        var logs = Path.Combine(bottleRoot, "logs");
        if (!Directory.Exists(logs)) return [];
        return Directory.EnumerateFiles(logs, "d3dm-pso-*.log").Order(StringComparer.Ordinal)
            .Select(f => Parse(f, File.ReadAllLines(f))).ToList();
    }

    public static PsoShimReport Parse(string file, IEnumerable<string> lines)
    {
        var status = new List<string>();
        var cases = new Dictionary<string, int>();
        var examples = new Dictionary<string, string>();
        string? summary = null;
        var repaired = 0;
        var caps = new List<string>();
        var compute = 0;
        var notable = new List<string>();
        var viewports = new List<string>();
        var queries = new List<string>();
        foreach (var line in lines)
        {
            if (line.StartsWith("shim") || line.StartsWith("first pipeline") || line.StartsWith("capture")) status.Add(line);
            else if (line.StartsWith("summary") || line.StartsWith("progress")) summary = line;   // the latest count wins
            else if (line.StartsWith("caps ")) caps.Add(line);
            else if (line.StartsWith("viewports ")) viewports.Add(line);
            else if (line.StartsWith("queries ")) queries.Add(line);
            else if (line.StartsWith("cs "))
            {
                compute++;
                if (!line.Contains(" names=-") || !line.Contains(" wave=0..0") || line.Contains("native16")) notable.Add(line);
            }
            else if (line.StartsWith("pso "))
            {
                var c = Case().Match(line) is { Success: true } m ? m.Groups[1].Value : "not understood";
                cases[c] = cases.GetValueOrDefault(c) + 1;
                examples.TryAdd(c, line);
                if (Fixed().IsMatch(line)) repaired++;
            }
        }
        return new PsoShimReport(file, status, cases, examples, summary) { Repaired = repaired, Caps = caps, ComputeShaders = compute, NotableCompute = notable, Viewports = viewports, Queries = queries };
    }
}
