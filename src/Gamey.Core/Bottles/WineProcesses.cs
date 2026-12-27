using System.Globalization;
using Gamey.Core.Util;

namespace Gamey.Core.Bottles;

/// <summary>One process of the ps listing.</summary>
public sealed record WineProc(int Pid, int Ppid, string Age, double Cpu, long RssKb, string Stat, string Command)
{
    /// <summary>The program's file name (or the Windows path for a Windows program).</summary>
    public string Program => Command.StartsWith('/') ? Path.GetFileName(Command.Split(' ', 2)[0]) : Command.Split(' ', 2)[0];
    public bool IsServer => Program == "wineserver";
    public bool IsZombie => Stat.StartsWith('Z');
}

/// <summary>A Wine process, the bottle it belongs to (if known) and whether it is left over.</summary>
public sealed record WineProcInfo(WineProc Proc, string? Bottle, bool Stray, string Reason);

/// <summary>
/// Finds the Wine processes on the Mac and tells the ones that are left over: a process whose bottle has no running
/// wineserver (it lost its server and nothing will ever close it), a wineserver of a bottle that doesn't exist, or
/// any Wine process while no wineserver runs at all. Parsing and classifying are pure, so tests use canned ps/lsof output.
/// </summary>
public static class WineProcesses
{
    private static readonly HashSet<string> WineBinaries = ["wineserver", "wine", "wine64", "wine-preloader", "wine64-preloader", "wineloader"];

    public const string PsColumns = "pid=,ppid=,etime=,%cpu=,rss=,stat=,command=";

    public static IEnumerable<WineProc> Parse(string psOutput)
    {
        foreach (var line in psOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Trim().Split(' ', 7, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 7) continue;
            if (!int.TryParse(f[0], out var pid) || !int.TryParse(f[1], out var ppid)) continue;
            var cpu = double.TryParse(f[3].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var c) ? c : 0;
            var rss = long.TryParse(f[4], out var r) ? r : 0;
            yield return new WineProc(pid, ppid, f[2], cpu, rss, f[5], f[6].Trim());
        }
    }

    public static bool IsWine(WineProc p) =>
        WineBinaries.Contains(p.Program) ||
        (p.Command.Length > 3 && char.IsLetter(p.Command[0]) && p.Command[1] == ':' && p.Command[2] == '\\');

    /// <summary>From <c>lsof -Fpfn</c> output: each process's working folder and the files it has open.</summary>
    public static (Dictionary<int, string> Cwd, Dictionary<int, List<string>> Files) ParseLsof(string lsof)
    {
        var cwd = new Dictionary<int, string>();
        var files = new Dictionary<int, List<string>>();
        int pid = 0; var isCwd = false;
        foreach (var line in lsof.Split('\n'))
        {
            if (line.StartsWith('p')) { int.TryParse(line[1..], out pid); isCwd = false; }
            else if (line.StartsWith('f')) isCwd = line == "fcwd";
            else if (line.StartsWith('n') && pid > 0)
            {
                if (isCwd) cwd[pid] = line[1..];
                else { if (!files.TryGetValue(pid, out var l)) files[pid] = l = []; l.Add(line[1..]); }
            }
        }
        return (cwd, files);
    }

    /// <summary>Classifies Wine processes. <paramref name="bottles"/> carries each bottle's prefix and its device/inode (the server folder name).</summary>
    public static List<WineProcInfo> Classify(IEnumerable<WineProc> procs, IReadOnlyList<(string Slug, string Prefix, (ulong Dev, ulong Ino)? Id)> bottles,
        string lsofOutput, IReadOnlySet<int>? selfPids = null)
    {
        var wine = procs.Where(IsWine).Where(p => selfPids is null || !selfPids.Contains(p.Pid)).ToList();
        var (cwd, files) = ParseLsof(lsofOutput);
        var serverDirs = wine.Where(p => p.IsServer && !p.IsZombie && cwd.ContainsKey(p.Pid))
            .Select(p => Path.GetFileName(cwd[p.Pid].TrimEnd('/'))).Where(n => n.StartsWith("server-")).ToHashSet();
        var running = RunningBottles.Running(bottles.Select(b => (b.Slug, b.Id)), serverDirs);
        var anyServer = wine.Any(p => p.IsServer && !p.IsZombie);

        string? BottleOf(WineProc p)
        {
            if (cwd.TryGetValue(p.Pid, out var dir) && Path.GetFileName(dir.TrimEnd('/')) is { } leaf && leaf.StartsWith("server-"))
                foreach (var b in bottles) if (b.Id is { } id && RunningBottles.ServerDirName(id.Dev, id.Ino) == leaf) return b.Slug;
            if (files.TryGetValue(p.Pid, out var open))
                foreach (var b in bottles)
                {
                    var root = b.Prefix.TrimEnd('/') + "/";
                    if (open.Any(f => f.StartsWith(root, StringComparison.Ordinal))) return b.Slug;
                }
            return null;
        }

        return wine.Select(p =>
        {
            if (p.IsZombie) return new WineProcInfo(p, BottleOf(p), false, "zombie (already dead; only its parent can clear it)");
            var bottle = BottleOf(p);
            if (bottle is not null)
                return running.Contains(bottle)
                    ? new WineProcInfo(p, bottle, false, "running")
                    : new WineProcInfo(p, bottle, true, "its wineserver is gone");
            if (p.IsServer) return new WineProcInfo(p, null, true, "wineserver of no known bottle");
            return anyServer
                ? new WineProcInfo(p, null, false, "bottle unknown")
                : new WineProcInfo(p, null, true, "no wineserver running at all");
        }).ToList();
    }

    /// <summary>Lists every Wine process on the Mac with its bottle and stray flag.</summary>
    public static async Task<List<WineProcInfo>> ScanAsync(IEnumerable<Bottle> bottles, CancellationToken ct = default)
    {
        var ps = await Proc.RunAsync("/bin/ps", ["-axo", PsColumns], ct: ct).ConfigureAwait(false);
        var wine = Parse(ps.Stdout).Where(IsWine).ToList();
        if (wine.Count == 0) return [];
        var list = bottles.Where(b => Directory.Exists(b.Layout.Prefix)).ToList();
        var ids = list.Count == 0 ? [] : await RunningBottles.IdsAsync(list.Select(b => b.Layout.Prefix), ct).ConfigureAwait(false);
        var lsof = await Proc.RunAsync("/usr/sbin/lsof", ["-p", string.Join(',', wine.Select(p => p.Pid)), "-Fpfn"], ct: ct).ConfigureAwait(false);
        return Classify(wine, list.Select(b => (b.Slug, b.Layout.Prefix, ids.GetValueOrDefault(b.Layout.Prefix))).ToList(), lsof.Stdout,
            new HashSet<int> { Environment.ProcessId });
    }

    /// <summary>Closes the given processes: SIGTERM, a short wait, then SIGKILL for whatever is left. Returns the pids that are gone.</summary>
    public static async Task<IReadOnlyList<int>> KillAsync(IEnumerable<int> pids, CancellationToken ct = default)
    {
        var all = pids.Distinct().ToList();
        if (all.Count == 0) return [];
        await Proc.RunAsync("/bin/kill", ["-TERM", .. all.Select(p => p.ToString())], ct: ct).ConfigureAwait(false);
        await Task.Delay(2000, ct).ConfigureAwait(false);
        var left = all.Where(Alive).ToList();
        if (left.Count > 0)
        {
            await Proc.RunAsync("/bin/kill", ["-KILL", .. left.Select(p => p.ToString())], ct: ct).ConfigureAwait(false);
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        return all.Where(p => !Alive(p)).ToList();
    }

    private static bool Alive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch (Exception) { return false; }
    }

    public static string Describe(WineProcInfo i)
    {
        var cmd = i.Proc.Command.Length > 70 ? i.Proc.Command[..67] + "..." : i.Proc.Command;
        return $"{i.Proc.Pid,7}  {i.Proc.Age,10}  {i.Proc.Cpu,5:0.0}%  {i.Proc.RssKb / 1024,5} MB  {(i.Bottle ?? "?"),-14} {(i.Stray ? "STRAY" : "ok   ")}  {cmd}";
    }
}
