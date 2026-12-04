using System.Globalization;
using System.Text.Json;

namespace Gamey.Core.Testing;

/// <summary>One raw-input event the probe received.</summary>
public sealed record ReceivedEvent(long TUs, long WallUs, int Dx, int Dy);

/// <summary>One mouse move the injector sent.</summary>
public sealed record SentEvent(long WallUs, long Dx, long Dy);

public sealed record ProbeOutput(IReadOnlyDictionary<string, long> Values, IReadOnlyList<ReceivedEvent> Events);

/// <summary>Turns the probe's and injector's files into numbers.</summary>
public static class MouseMetrics
{
    public static ProbeOutput ParseProbe(string text)
    {
        var values = new Dictionary<string, long>();
        var events = new List<ReceivedEvent>();
        var inCsv = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line == "---") { inCsv = true; continue; }
            if (!inCsv)
            {
                var eq = line.IndexOf('=');
                if (eq > 0 && long.TryParse(line[(eq + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) values[line[..eq]] = v;
            }
            else if (!line.StartsWith("t_us"))
            {
                var f = line.Split(',');
                if (f.Length == 4 && long.TryParse(f[0], out var t) && long.TryParse(f[1], out var w) && int.TryParse(f[2], out var dx) && int.TryParse(f[3], out var dy))
                    events.Add(new ReceivedEvent(t, w, dx, dy));
            }
        }
        return new ProbeOutput(values, events);
    }

    public static IReadOnlyList<SentEvent> ParseSent(string csv)
    {
        var sent = new List<SentEvent>();
        foreach (var raw in csv.Split('\n'))
        {
            var f = raw.Trim().Split(',');
            if (f.Length == 3 && long.TryParse(f[0], out var w) && long.TryParse(f[1], out var dx) && long.TryParse(f[2], out var dy)) sent.Add(new SentEvent(w, dx, dy));
        }
        return sent;
    }

    /// <summary>
    /// <paramref name="expectedRatio"/>: how many counts the probe should see per count sent (2 with Retina mode, which
    /// reports mouse movement in pixels, 1 without).
    /// </summary>
    public static IReadOnlyDictionary<string, double> Compute(ProbeOutput probe, IReadOnlyList<SentEvent> sent, double inputSeconds, double expectedRatio)
    {
        var m = new Dictionary<string, double>();
        var sentX = sent.Sum(s => (double)s.Dx);
        var sentY = sent.Sum(s => (double)s.Dy);
        var axisX = Math.Abs(sentX) >= Math.Abs(sentY);
        var sentTotal = axisX ? sentX : sentY;
        var got = probe.Events.Sum(e => axisX ? (double)e.Dx : e.Dy);

        if (sent.Count == 0 || sentTotal == 0) return m;
        var ratio = got / sentTotal;
        m["received_ratio"] = ratio;
        m["delivery_error_pct"] = Math.Abs(ratio / expectedRatio - 1) * 100;
        m["events_per_s"] = probe.Events.Count / Math.Max(inputSeconds, 0.001);

        var gaps = new List<double>();
        for (var i = 1; i < probe.Events.Count; i++) gaps.Add((probe.Events[i].TUs - probe.Events[i - 1].TUs) / 1000.0);
        if (gaps.Count > 0) { m["interval_p50_ms"] = Stats.Percentile(gaps, 50); m["interval_p99_ms"] = Stats.Percentile(gaps, 99); }

        // Latency by matching progress: an event that brings the received total to 40% of everything received has "caught up"
        // with the moment the injector had sent 40% of everything it sent. Proportional, so lost or invented movement
        // (cursor jumps) can't make an event match a moment that hasn't happened yet. Works when many moves arrive as one event.
        var lat = new List<double>();
        var cum = new double[sent.Count];
        var run = 0.0;
        for (var i = 0; i < sent.Count; i++) { run += axisX ? sent[i].Dx : sent[i].Dy; cum[i] = run; }
        var dir = Math.Sign(sentTotal);
        if (Math.Sign(got) == dir)
        {
            var rcv = 0.0;
            foreach (var e in probe.Events)
            {
                rcv += axisX ? e.Dx : e.Dy;
                var fraction = Math.Clamp(rcv / got, 0, 1);
                var idx = Array.FindIndex(cum, c => c / sentTotal >= fraction - 1e-9);
                if (idx < 0) idx = sent.Count - 1;
                var ms = (e.WallUs - sent[idx].WallUs) / 1000.0;
                if (ms >= 0) lat.Add(ms);       // an event can't arrive before its movement was sent; anything else is clock noise
            }
        }
        if (lat.Count > 0) { m["latency_p50_ms"] = Stats.Percentile(lat, 50); m["latency_p95_ms"] = Stats.Percentile(lat, 95); }
        return m;
    }

    /// <summary>What the patch itself counted (WINEMAC_INPUT_STATS), for the probe's process. Informational.</summary>
    public static IReadOnlyDictionary<string, double> PatchCounters(IEnumerable<string> jsonLines, string exeName)
    {
        var totals = new Dictionary<string, double>();
        foreach (var line in jsonLines)
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("exe", out var exe) || !string.Equals(exe.GetString(), exeName, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var key in new[] { "mac_moves", "mac_dx", "mouselook_moves", "mouselook_posted", "dropped_after_warp", "raw_moves", "raw_dx", "pointer_ignored", "warps" })
                    if (root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number)
                        totals[key] = totals.GetValueOrDefault(key) + v.GetDouble();
            }
            catch (JsonException) { /* partial last line */ }
        }
        return totals;
    }
}

public static class Stats
{
    public static double Percentile(IReadOnlyList<double> values, double p)
    {
        if (values.Count == 0) return double.NaN;
        var s = values.OrderBy(v => v).ToArray();
        var rank = p / 100.0 * (s.Length - 1);
        var lo = (int)Math.Floor(rank);
        var hi = (int)Math.Ceiling(rank);
        return s[lo] + (s[hi] - s[lo]) * (rank - lo);
    }

    public static double Median(IReadOnlyList<double> values) => Percentile(values, 50);

    /// <summary>How much repeated runs disagree, relative to their middle value (0 = identical).</summary>
    public static double Spread(IReadOnlyList<double> values)
    {
        if (values.Count < 2) return 0;
        var med = Math.Abs(Median(values));
        var range = values.Max() - values.Min();
        return med < 1e-9 ? range : range / med;
    }
}
