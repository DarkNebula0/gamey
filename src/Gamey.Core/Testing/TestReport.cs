using System.Globalization;
using System.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Gamey.Core.Testing;

public sealed class ArmResult
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public Dictionary<string, string> Environment { get; set; } = new();
    public string? Skipped { get; set; }
    /// <summary>One entry per repetition: metric → value.</summary>
    public List<Dictionary<string, double>> Runs { get; set; } = new();
    /// <summary>What the Wine patch counted itself, per repetition (informational).</summary>
    public List<Dictionary<string, double>> PatchCounters { get; set; } = new();
}

public sealed class ArmComparison
{
    public string Arm { get; set; } = "";
    public string Baseline { get; set; } = "";
    public List<MetricComparison> Metrics { get; set; } = new();
}

public sealed class TestReport
{
    public string Test { get; set; } = "";
    public string TestName { get; set; } = "";
    public string Date { get; set; } = "";
    public string Bottle { get; set; } = "";
    public string? Engine { get; set; }
    public string? EngineFingerprint { get; set; }
    public string MacOs { get; set; } = "";
    public string InputKind { get; set; } = "synthetic (CGEvent)";
    public double ExpectedRatio { get; set; } = 1;
    public int Runs { get; set; }
    public List<ArmResult> Arms { get; set; } = new();
    public List<ArmComparison> Comparisons { get; set; } = new();

    private static readonly ISerializer Ser = new SerializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull).Build();
    private static readonly IDeserializer De = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).IgnoreUnmatchedProperties().Build();

    public string ToYaml() => "# Written by Gamey. A test report: every number is the median of the repeated runs listed under each arm.\n" + Ser.Serialize(this);
    public static TestReport FromYaml(string yaml) => De.Deserialize<TestReport>(yaml);

    /// <summary>Fills <see cref="Comparisons"/>: every arm against the first one.</summary>
    public void Compare(IReadOnlyList<TestMetric> metrics)
    {
        Comparisons.Clear();
        var active = Arms.Where(a => a.Skipped is null && a.Runs.Count > 0).ToList();
        if (active.Count < 2) return;
        var baseline = active[0];
        foreach (var arm in active.Skip(1))
        {
            var cmp = new ArmComparison { Arm = arm.Name, Baseline = baseline.Name };
            foreach (var metric in metrics)
            {
                var b = baseline.Runs.Where(r => r.ContainsKey(metric.Name!)).Select(r => r[metric.Name!]).ToList();
                var v = arm.Runs.Where(r => r.ContainsKey(metric.Name!)).Select(r => r[metric.Name!]).ToList();
                if (b.Count > 0 && v.Count > 0) cmp.Metrics.Add(Verdicts.Compare(metric, b, v));
            }
            Comparisons.Add(cmp);
        }
    }

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine($"# {TestName}");
        sb.AppendLine();
        sb.AppendLine($"- Bottle: {Bottle} · engine: {Engine ?? "?"} {EngineFingerprint?[..Math.Min(8, EngineFingerprint.Length)]} · macOS {MacOs}");
        sb.AppendLine($"- Input: {InputKind}, {Runs} runs per arm, {Date}");
        sb.AppendLine();
        foreach (var arm in Arms.Where(a => a.Skipped is not null)) sb.AppendLine($"- **{arm.Name}** was not run: {arm.Skipped}");
        foreach (var c in Comparisons)
        {
            sb.AppendLine($"## {c.Arm} vs {c.Baseline}");
            sb.AppendLine();
            sb.AppendLine($"| Measure | {c.Baseline} | {c.Arm} | Change | Result |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var m in c.Metrics)
            {
                var change = double.IsInfinity(m.ChangePct) ? "n/a" : m.ChangePct.ToString("+0.#;-0.#;0", inv) + "%";
                var unit = m.Unit.Length > 0 ? " " + m.Unit : "";
                var why = m.Verdict is Verdict.Same && !m.Separated ? " – runs overlap, not proven" : "";
                sb.AppendLine($"| {m.Label} | {m.Baseline.ToString("0.##", inv)}{unit} | {m.Value.ToString("0.##", inv)}{unit} | {change} | {m.Verdict}{why} |");
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
