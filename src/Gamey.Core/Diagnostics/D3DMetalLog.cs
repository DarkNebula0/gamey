using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Gamey.Core.Diagnostics;

/// <summary>One message D3DMetal wrote to the macOS unified log.</summary>
public sealed record D3DMetalEvent(DateTimeOffset Time, int Pid, string Type, string Message, string ProcessPath);

/// <summary>What one game process told us through D3DMetal's log.</summary>
public sealed record D3DMetalProcessReport(
    int Pid, string ProcessPath, DateTimeOffset First, DateTimeOffset Last, string Api,
    int FailedPipelines, IReadOnlyDictionary<string, int> FailedStages, IReadOnlyDictionary<string, int> Unsupported,
    IReadOnlyDictionary<string, int> Other)
{
    /// <summary>The Metal compiler's own text for each failed stage (distinct text → count), e.g. why a fragment shader was rejected.</summary>
    public IReadOnlyDictionary<string, int> FailedStageDetails { get; init; } = new Dictionary<string, int>();

    /// <summary>True when macOS hid the compiler text as &lt;private&gt;: private data is not enabled for the D3DMetal subsystem.</summary>
    public bool DetailsRedacted { get; init; }

    /// <summary>A pipeline D3DMetal could not build is replaced by one that draws nothing: missing or flickering parts of the picture.</summary>
    public bool Healthy => FailedPipelines == 0 && FailedStages.Count == 0;
}

/// <summary>
/// Reads Apple D3DMetal's messages. D3DMetal never writes to Wine's output: it logs to the unified log under the
/// subsystem "D3DMetal" (its log level is fixed in the binary, there is no switch). The detail text of a failed
/// shader stage is marked private by D3DMetal, so macOS shows it as &lt;private&gt; unless private data is
/// enabled for the subsystem (docs/d3dmetal-logging.md); the stage and error code are public.
/// The process path macOS reports is looked up by the binary's UUID, so with several copies of one engine it can
/// name another copy: tell runs apart by process id and time, not by that path.
/// </summary>
public static class D3DMetalLog
{
    public const string Subsystem = "D3DMetal";

    /// <summary>Asks macOS for D3DMetal's messages of the last <paramref name="last"/> (e.g. "30m", "2h").</summary>
    public static async Task<IReadOnlyList<D3DMetalEvent>> ReadAsync(string last = "30m", CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("/usr/bin/log")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            ArgumentList = { "show", "--last", last, "--style", "ndjson", "--info", "--debug", "--predicate", $"subsystem == \"{Subsystem}\"" },
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not run /usr/bin/log.");
        var text = await p.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        return Parse(text);
    }

    /// <summary>Parses `log show --style ndjson` output; lines that are not log events are skipped.</summary>
    public static IReadOnlyList<D3DMetalEvent> Parse(string ndjson)
    {
        var list = new List<D3DMetalEvent>();
        foreach (var line in ndjson.Split('\n'))
        {
            if (!line.StartsWith('{')) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                if (!r.TryGetProperty("eventMessage", out var msg) || !r.TryGetProperty("processID", out var pid)) continue;
                var time = r.TryGetProperty("timestamp", out var ts) && DateTimeOffset.TryParse(ts.GetString(), out var t) ? t : DateTimeOffset.MinValue;
                list.Add(new D3DMetalEvent(time, pid.GetInt32(), r.TryGetProperty("messageType", out var mt) ? mt.GetString() ?? "" : "",
                    msg.GetString() ?? "", r.TryGetProperty("processImagePath", out var pp) ? pp.GetString() ?? "" : ""));
            }
            catch (JsonException) { }
        }
        return list;
    }

    // format string in D3DMetal: "Failed to compile stage %s - error:%u, %s" – the last %s is the Metal compiler's text
    private static readonly Regex FailedStage = new(@"Failed to compile stage (\w+) - error:(\d+)(?:,\s*(.*))?", RegexOptions.Compiled | RegexOptions.Singleline);
    public const string Redacted = "<private>";
    private static readonly Regex Numbers = new(@"0x[0-9a-fA-F]+|\b\d+\b", RegexOptions.Compiled);

    /// <summary>One report per process, oldest first.</summary>
    public static IReadOnlyList<D3DMetalProcessReport> Summarize(IEnumerable<D3DMetalEvent> events)
    {
        var reports = new List<D3DMetalProcessReport>();
        foreach (var g in events.GroupBy(e => e.Pid))
        {
            var failedPipelines = 0;
            var stages = new Dictionary<string, int>();
            var unsupported = new Dictionary<string, int>();
            var other = new Dictionary<string, int>();
            var details = new Dictionary<string, int>();
            bool d3d11 = false, d3d12 = false, redacted = false;
            foreach (var e in g)
            {
                var m = e.Message.Trim();
                if (m.Contains("D3D11")) d3d11 = true;
                if (m.Contains("D3D12")) d3d12 = true;
                if (m.Contains("Failed to compile a pipeline")) { failedPipelines++; continue; }
                if (FailedStage.Match(m) is { Success: true } fs)
                {
                    Bump(stages, $"{fs.Groups[1].Value} (error {fs.Groups[2].Value})");
                    var detail = fs.Groups[3].Value.Trim();
                    if (detail == Redacted) redacted = true;
                    else if (detail.Length > 0) Bump(details, detail);
                    continue;
                }
                if (m.Contains("Failed to compile") && m.Contains("function")) continue;   // the line before "marking PSO as no-op": counted there
                if (m.StartsWith("Unsupported:")) { Bump(unsupported, m["Unsupported:".Length..].Trim()); continue; }
                Bump(other, Numbers.Replace(m, "#"));
            }
            var api = d3d12 ? "D3D12" : d3d11 ? "D3D11" : "?";
            reports.Add(new D3DMetalProcessReport(g.Key, g.First().ProcessPath, g.Min(e => e.Time), g.Max(e => e.Time), api,
                failedPipelines, stages, unsupported, other) { FailedStageDetails = details, DetailsRedacted = redacted });
        }
        return reports.OrderBy(r => r.First).ToList();
    }

    private static void Bump(Dictionary<string, int> d, string key) => d[key] = d.GetValueOrDefault(key) + 1;
}
