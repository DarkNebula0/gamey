namespace Gamey.Core.Diagnostics;

/// <summary>
/// GPU frame captures of a running game (debug tag "gpu-capture" of the feature d3dmetal-pso-fix): the shim watches a
/// trigger file in the bottle's logs and writes a .gputrace for Xcode into logs/captures/. A capture is only complete
/// when the shim logs "capture … done" – Metal writes the index and metadata last, after a long pause.
/// </summary>
public static class GpuCapture
{
    public static string TriggerPath(string bottleRoot) => Path.Combine(bottleRoot, "logs", "d3dm-pso-capture-now");
    public static string CapturesDir(string bottleRoot) => Path.Combine(bottleRoot, "logs", "captures");

    /// <summary>The newest shim log, if any.</summary>
    public static string? NewestLog(string bottleRoot)
    {
        var logs = Path.Combine(bottleRoot, "logs");
        if (!Directory.Exists(logs)) return null;
        return Directory.EnumerateFiles(logs, "d3dm-pso-*.log").Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
    }

    /// <summary>True when the newest shim log says it waits for a trigger (the game runs with the gpu-capture tag).</summary>
    public static bool IsReady(string bottleRoot) =>
        NewestLog(bottleRoot) is { } log && ReadLines(log).Any(l => l.StartsWith("capture ready"));

    /// <summary>Asks the shim for a capture of <paramref name="milliseconds"/>; the name (letters, digits, dashes) goes into the file name.</summary>
    public static void Trigger(string bottleRoot, int milliseconds, string? name = null) =>
        File.WriteAllText(TriggerPath(bottleRoot), name is { Length: > 0 } ? $"{milliseconds} {name}" : milliseconds.ToString());

    /// <summary>State of the capture after the <paramref name="knownLines"/> lines that were in the log before the trigger.</summary>
    public sealed record State(string? Started, string? Done, string? Failed);

    public static State Read(string log, int knownLines)
    {
        string? started = null, done = null, failed = null;
        foreach (var line in ReadLines(log).Skip(knownLines))
        {
            if (!line.StartsWith("capture t=")) continue;
            var path = line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..];
            if (line.Contains(" started: ")) started = path[(path.IndexOf("-> ", StringComparison.Ordinal) is var i and >= 0 ? i + 3 : 0)..];
            else if (line.Contains(" done: ")) done = path;
            else if (line.Contains(" failed: ")) failed = path;
        }
        return new State(started, done, failed);
    }

    public static int LineCount(string log) => ReadLines(log).Count();

    public static long SizeOf(string dir) => Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;

    // the shim keeps the log open and appends; read it shared
    private static IEnumerable<string> ReadLines(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var r = new StreamReader(s);
        while (r.ReadLine() is { } line) yield return line;
    }
}
