using System.Globalization;

namespace Gamey.App.ViewModels;

/// <summary>Numbers and dates the way the app writes them.</summary>
public static class Format
{
    private static readonly CultureInfo En = CultureInfo.InvariantCulture;

    public static string Size(long bytes) => bytes switch
    {
        >= 1_000_000_000_000 => (bytes / 1e12).ToString("0.0", En) + " TB",
        >= 1_000_000_000 => (bytes / 1e9).ToString("0", En) + " GB",
        >= 1_000_000 => (bytes / 1e6).ToString("0", En) + " MB",
        _ => "under 1 MB",
    };

    /// <summary>"2026-12-13" → "13 Dec 2026"; anything else stays as it is.</summary>
    public static string Day(string date) => DateTime.TryParseExact(date, "yyyy-MM-dd", En, DateTimeStyles.None, out var d) ? d.ToString("d MMM yyyy", En) : date;

    /// <summary>What a long job does, in plain words; the compiler's own words are for those who asked for technical details.</summary>
    public static string Step(string step, bool details) => !details && step.StartsWith("Building the engine", StringComparison.Ordinal) ? "Building the game engine. This is the longest part." : step;

    public static string Games(int n) => n == 1 ? "1 game" : $"{n} games";

    public static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        static string N(double v, string unit) => (int)v == 1 ? $"1 {unit} ago" : $"{(int)v} {unit}s ago";
        return d.TotalMinutes < 2 ? "just now" : d.TotalHours < 1 ? N(d.TotalMinutes, "minute") : d.TotalDays < 1 ? N(d.TotalHours, "hour") : N(d.TotalDays, "day");
    }

    /// <summary>"A, B and C".</summary>
    public static string And(IReadOnlyList<string> names) => names.Count switch { 0 => "", 1 => names[0], _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1] };
}
