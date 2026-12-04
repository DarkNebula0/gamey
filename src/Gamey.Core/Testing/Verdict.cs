namespace Gamey.Core.Testing;

public enum Verdict { Better, Same, Worse, Info }

public sealed class MetricComparison
{
    public string Metric { get; set; } = "";
    public string Label { get; set; } = "";
    public string Unit { get; set; } = "";
    public string Better { get; set; } = "info";
    public double Baseline { get; set; }
    public double Value { get; set; }
    public double ChangePct { get; set; }
    public double NoisePct { get; set; }
    /// <summary>Every run of one side beats every run of the other.</summary>
    public bool Separated { get; set; }
    public Verdict Verdict { get; set; }
}

public static class Verdicts
{
    /// <summary>Smallest change in the middle value that can ever count as real.</summary>
    public const double MinimumChange = 0.05;

    /// <summary>
    /// A change counts when the middle value moves by more than 5% AND every run of one side beats every run of the other
    /// (the ranges don't overlap). With three runs each that happens by luck only 1 time in 20 – so "better" is not luck.
    /// Otherwise the answer is "Same" (not proven different), however big the middle values' gap looks.
    /// </summary>
    public static MetricComparison Compare(TestMetric metric, IReadOnlyList<double> baselineRuns, IReadOnlyList<double> armRuns)
    {
        var b = Stats.Median(baselineRuns);
        var v = Stats.Median(armRuns);
        var noise = Math.Max(Stats.Spread(baselineRuns), Stats.Spread(armRuns));
        var change = Math.Abs(b) < 1e-9 ? (Math.Abs(v) < 1e-9 ? 0 : double.PositiveInfinity * Math.Sign(v)) : (v - b) / Math.Abs(b);
        var separated = armRuns.Min() > baselineRuns.Max() || armRuns.Max() < baselineRuns.Min();
        var better = metric.Better ?? "info";
        Verdict verdict;
        if (better == "info") verdict = Verdict.Info;
        else if (Math.Abs(change) <= MinimumChange || !separated) verdict = Verdict.Same;
        else verdict = (change > 0) == (better == "higher") ? Verdict.Better : Verdict.Worse;
        return new MetricComparison
        {
            Metric = metric.Name ?? "", Label = metric.Label ?? metric.Name ?? "", Unit = metric.Unit ?? "", Better = better,
            Baseline = b, Value = v, ChangePct = change * 100, NoisePct = noise * 100, Separated = separated, Verdict = verdict,
        };
    }
}
