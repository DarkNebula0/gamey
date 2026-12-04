using System.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Gamey.Core.Testing.Checks;

public static class CheckVerdict
{
    public const string Usable = "USABLE";
    public const string NotUsable = "NOT USABLE";
    /// <summary>Nothing failed, but a required check couldn't be measured, so it isn't shown to work.</summary>
    public const string NotProven = "NOT PROVEN";
}

/// <summary>A saved check run: the checklist, the evidence, and what it ran on.</summary>
public sealed class CheckReport
{
    public string Test { get; set; } = "";
    public string TestName { get; set; } = "";
    public string Date { get; set; } = "";
    public string Bottle { get; set; } = "";
    public string? Engine { get; set; }
    public string? EngineFingerprint { get; set; }
    public string? WineProgram { get; set; }
    public string? Runtime { get; set; }
    public string? RuntimeFiles { get; set; }
    public string? MacOs { get; set; }
    public string? Chip { get; set; }
    public string? GameyVersion { get; set; }
    public string Verdict { get; set; } = CheckVerdict.NotProven;
    public string DeveloperTools { get; set; } = "";
    public List<CheckResult> Results { get; set; } = new();

    private static readonly ISerializer Ser = new SerializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull | DefaultValuesHandling.OmitEmptyCollections).Build();
    private static readonly IDeserializer De = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).IgnoreUnmatchedProperties().Build();

    public string ToYaml() => "# Written by Gamey. A check report: what was asked, what was found, and the evidence for each answer.\n" + Ser.Serialize(this);
    public static CheckReport FromYaml(string yaml) => De.Deserialize<CheckReport>(yaml);

    /// <summary>Required failures → NOT USABLE; else required checks that couldn't be measured → NOT PROVEN; else USABLE.</summary>
    public static string VerdictFor(IEnumerable<CheckResult> results)
    {
        var required = results.Where(r => r.Level == CheckLevel.Required).ToList();
        if (required.Any(r => r.Status == CheckStatus.Fail)) return CheckVerdict.NotUsable;
        if (required.Count == 0 || required.Any(r => r.Status != CheckStatus.Pass)) return CheckVerdict.NotProven;
        return CheckVerdict.Usable;
    }

    /// <summary>"1 of 3 present" for the advisory developer-tool checks.</summary>
    public static string DeveloperToolsLine(IEnumerable<CheckResult> results)
    {
        var tools = results.Where(r => r.Id.StartsWith("dev_", StringComparison.Ordinal)).ToList();
        return tools.Count == 0 ? "" : $"{tools.Count(r => r.Status == CheckStatus.Pass)} of {tools.Count} present";
    }

    public static string Mark(string status) => status switch
    {
        CheckStatus.Pass => "✔",
        CheckStatus.Fail => "✖",
        CheckStatus.Warn => "⚠",
        _ => "–",
    };

    public string ToText(bool evidence = true)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{TestName} – {Bottle}");
        sb.AppendLine();
        sb.AppendLine($"  Result: {Verdict}" + (DeveloperTools.Length > 0 ? $"      Developer tools: {DeveloperTools}" : ""));
        sb.AppendLine();
        foreach (var r in Results)
        {
            var kind = r.Level == CheckLevel.Advisory ? " (extra)" : "";
            sb.AppendLine($"  {Mark(r.Status)} {r.Title}{kind}");
            sb.AppendLine($"      {r.Summary}");
            if (evidence) foreach (var e in r.Evidence) sb.AppendLine($"        · {e}");
            if (r.Status is CheckStatus.Fail or CheckStatus.Warn && r.Fix is not null) sb.AppendLine($"      → {r.Fix}");
        }
        return sb.ToString();
    }

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {TestName}");
        sb.AppendLine();
        sb.AppendLine($"**Result: {Verdict}**" + (DeveloperTools.Length > 0 ? $" · Developer tools: {DeveloperTools}" : ""));
        sb.AppendLine();
        sb.AppendLine($"- Bottle: {Bottle} · {Date}");
        sb.AppendLine($"- Engine: {Engine ?? "?"} {EngineFingerprint?[..Math.Min(8, EngineFingerprint.Length)]} · Wine: `{WineProgram}`");
        if (Runtime is not null) sb.AppendLine($"- Runtime: {Runtime} ({RuntimeFiles})");
        sb.AppendLine($"- Mac: {Chip}, macOS {MacOs} · Gamey {GameyVersion}");
        sb.AppendLine();
        sb.AppendLine("| | Check | Result |");
        sb.AppendLine("|---|---|---|");
        foreach (var r in Results) sb.AppendLine($"| {Mark(r.Status)} | {r.Title}{(r.Level == CheckLevel.Advisory ? " *(extra)*" : "")} | {r.Summary.Replace("|", "\\|")} |");
        sb.AppendLine();
        sb.AppendLine("## Evidence");
        foreach (var r in Results)
        {
            sb.AppendLine();
            sb.AppendLine($"### {Mark(r.Status)} {r.Title}");
            sb.AppendLine(r.Summary);
            if (r.Evidence.Count > 0) { sb.AppendLine(); sb.AppendLine("```"); foreach (var e in r.Evidence) sb.AppendLine(e); sb.AppendLine("```"); }
            if (r.Status is CheckStatus.Fail or CheckStatus.Warn && r.Fix is not null) sb.AppendLine($"\n**Fix:** {r.Fix}");
        }
        return sb.ToString();
    }
}
