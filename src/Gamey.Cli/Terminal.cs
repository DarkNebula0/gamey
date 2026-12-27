using Gamey.Core.Engines;

namespace Gamey.Cli;

/// <summary>What several commands print the same way.</summary>
internal static class Terminal
{
    private static long _lastPercent = -1;

    public static void Wip(string? warning)
    {
        if (warning is null) return;
        var old = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"⚠ {warning}");
        Console.ForegroundColor = old;
    }

    /// <summary>A download's progress, on a terminal only.</summary>
    public static void Download(long done, long? total)
    {
        if (Console.IsErrorRedirected || total is not { } t || t <= 0) return;      // no progress meter in logs or pipes
        var percent = done * 100 / t;
        if (percent == _lastPercent) return;
        _lastPercent = percent;
        Console.Error.Write($"\r  downloading… {percent,3}%  ({done / 1_000_000} of {t / 1_000_000} MB)");
    }
}

/// <summary>One line per step; on a terminal the latest output line is shown live next to it.</summary>
internal sealed class ConsoleProgress : IProgress<BuildProgress>
{
    private DateTime _lastLine = DateTime.MinValue;
    private readonly DateTime _start = DateTime.UtcNow;
    private readonly Dictionary<string, DateTime> _unitStart = new();

    private static void ClearLine() { if (!Console.IsErrorRedirected) Console.Error.Write("\r\u001b[2K"); }

    public void Report(BuildProgress p)
    {
        switch (p.Event)
        {
            case "start": _unitStart[p.Unit] = DateTime.UtcNow; ClearLine(); Console.WriteLine($"▶ {p.Unit}"); break;
            case "done": ClearLine(); Console.WriteLine($"✔ {p.Unit}  ({(DateTime.UtcNow - _unitStart.GetValueOrDefault(p.Unit, DateTime.UtcNow)).TotalSeconds:0}s)"); break;
            case "skip": Console.WriteLine($"↷ {p.Unit}  (already done)"); break;
            case "line":
                if (Console.IsErrorRedirected || p.Line is null || (DateTime.UtcNow - _lastLine).TotalMilliseconds < 150) return;
                _lastLine = DateTime.UtcNow;
                var width = Math.Max(20, Console.WindowWidth - 4);
                var text = p.Line.Length > width ? p.Line[..width] : p.Line;
                Console.Error.Write($"\r\u001b[2K  {text}");
                break;
        }
    }
}

/// <summary>Ctrl+C asks the build to stop cleanly (it can be resumed).</summary>
internal static class ConsoleCancel
{
    private static readonly CancellationTokenSource Source = new();
    static ConsoleCancel() => Console.CancelKeyPress += (_, e) => { e.Cancel = true; Source.Cancel(); };
    public static CancellationToken Token => Source.Token;
}
