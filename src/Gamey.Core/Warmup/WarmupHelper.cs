using System.Reflection;
using Gamey.Core.Bottles;
using Gamey.Core.Testing;

namespace Gamey.Core.Warmup;

/// <summary>What one helper process reported when it finished its shard.</summary>
public sealed record ShardResult(int Compiled, int Missing, int FormatUnsupported, int Failed, int Recorded, int InShard, double Seconds, int Slow = 0)
{
    public static ShardResult? Read(string file)
    {
        if (!File.Exists(file)) return null;
        var v = File.ReadAllLines(file).Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        int I(string k) => v.TryGetValue(k, out var s) && int.TryParse(s, out var n) ? n : 0;
        return new ShardResult(I("ok"), I("missing"), I("rtfail"), I("failed"), I("recorded"), I("shard"),
            v.TryGetValue("seconds", out var sec) && double.TryParse(sec, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0, I("slow"));
    }
}

/// <summary>The Windows program that compiles recorded pipelines inside the bottle: its source ships inside Gamey and is built with the bundled mingw.</summary>
public static class WarmupHelper
{
    public static string Source()
    {
        using var s = typeof(WarmupHelper).Assembly.GetManifestResourceStream("warmup_helper.cpp") ?? throw new InvalidOperationException("warmup_helper.cpp is not embedded.");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public static Task<string> EnsureBuiltAsync(string home, CancellationToken ct) =>
        new ProbeTools(home).EnsureBuiltAsync("warmup-helper", Source(), ".exe", ["d3d11", "dxguid"], cpp: true, Path.Combine(home, "tools", "warmup"), ct);

    /// <summary>The Windows view of a Mac path in a Wine prefix: Z: is the Mac's root.</summary>
    public static string WindowsPath(string unixPath) => "Z:" + unixPath.Replace('/', '\\');

    public static string UnixPath(string windowsPath) => windowsPath.StartsWith("Z:", StringComparison.OrdinalIgnoreCase) ? windowsPath[2..].Replace('\\', '/') : windowsPath;
}
