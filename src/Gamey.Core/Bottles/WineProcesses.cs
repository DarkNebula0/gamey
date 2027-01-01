using System.Globalization;
using System.Text.RegularExpressions;
using Gamey.Core.Util;

namespace Gamey.Core.Bottles;

/// <summary>One process of the ps listing.</summary>
public sealed record WineProc(int Pid, int Ppid, string Age, double Cpu, long RssKb, string Stat, string Command)
{
    // ps doesn't say where the program ends and its arguments begin, and Gamey's folder may have spaces in its name
    // (/Volumes/My Drive/…): a Wine program is the path up to its known name, unless another path starts before that.
    private static readonly Regex WinePath = new(@"^/(?:(?! /).)*?/(?:wineserver|wineloader|wine(?:64)?(?:-preloader)?)(?= |$)", RegexOptions.Compiled);

    // Wine shows a Windows program the way it was started: with its full path, a relative one (.\crs-handler.exe) or only its
    // name (start.exe /exec …). A Mac program's path has a slash, and an .exe after the first word is only an argument (mono x.exe).
    private static readonly Regex WindowsProgram = new(@"^(?:[A-Za-z]:\\|\.{1,2}\\|[^/\s]+\.exe(?=\s|$))", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The Mac program's full path; for a Windows program the start of its Windows path.</summary>
    public string ProgramPath => WinePath.Match(Command) is { Success: true } m ? m.Value : Command.Split(' ', 2)[0];
    /// <summary>The program's file name (or the Windows path for a Windows program).</summary>
    public string Program => Command.StartsWith('/') ? Path.GetFileName(ProgramPath) : ProgramPath;
    public bool IsWindows => WindowsProgram.IsMatch(Command);
    public bool IsServer => Program == "wineserver";
    public bool IsZombie => Stat.StartsWith('Z');
}

/// <summary>A Wine process, the bottle it belongs to (if known) and whether it is left over.</summary>
public sealed record WineProcInfo(WineProc Proc, string? Bottle, bool Stray, string Reason);

/// <summary>
/// Finds the Wine processes on the Mac and tells the ones that are left over: a process whose bottle has no running
/// wineserver (it lost its server and nothing will ever close it), a wineserver of a bottle that doesn't exist, or a
/// program of Gamey's while none of its wineservers runs. Strays get killed, so only what is known to be Gamey's can be
/// one: the Wine of other apps (CrossOver, Whisky…) and processes nothing is known about never are. Parsing and classifying are pure, so tests use canned ps/lsof output.
/// </summary>
public static class WineProcesses
{
    private static readonly HashSet<string> WineBinaries = ["wineserver", "wine", "wine64", "wine-preloader", "wine64-preloader", "wineloader"];

    // Wine keeps files of each running program in its wineserver's folder, on the Mac's own disk: they are still there when
    // the bottle's drive was unplugged and nothing else says which bottle the program belongs to.
    private static readonly Regex ServerFolder = new(@"/\.wine-\d+/(server-[0-9a-f]+-[0-9a-f]+)/", RegexOptions.Compiled);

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

    public static bool IsWine(WineProc p) => p.IsWindows || WineBinaries.Contains(p.Program);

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

    /// <summary>The processes that have a file open under <paramref name="folder"/> (their working folder counts).</summary>
    public static IReadOnlySet<int> Using(string lsofOutput, string folder)
    {
        var (cwd, files) = ParseLsof(lsofOutput);
        return files.Where(f => f.Value.Any(x => Under(x, folder))).Select(f => f.Key)
            .Concat(cwd.Where(c => Under(c.Value + "/", folder)).Select(c => c.Key)).ToHashSet();
    }

    /// <summary>The wineserver folder (server-…) a process works in or has a file open in, or null.</summary>
    private static string? ServerDirOf(int pid, Dictionary<int, string> cwd, Dictionary<int, List<string>> files)
    {
        if (cwd.TryGetValue(pid, out var d) && Path.GetFileName(d.TrimEnd('/')) is { } leaf && leaf.StartsWith("server-", StringComparison.Ordinal)) return leaf;
        return files.TryGetValue(pid, out var open) ? open.Select(f => ServerFolder.Match(f)).FirstOrDefault(m => m.Success)?.Groups[1].Value : null;
    }

    private static bool Under(string path, string folder) => path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal);

    /// <summary>Classifies Wine processes.</summary>
    /// <param name="bottles">Each bottle's prefix and its device/inode (the server folder name).</param>
    /// <param name="home">Gamey's storage folder: engines and bottles live there, so what runs from or in it is Gamey's.</param>
    public static List<WineProcInfo> Classify(IEnumerable<WineProc> procs, IReadOnlyList<(string Slug, string Prefix, (ulong Dev, ulong Ino)? Id)> bottles,
        string lsofOutput, string home, IReadOnlySet<int>? selfPids = null)
    {
        var wine = procs.Where(IsWine).Where(p => selfPids is null || !selfPids.Contains(p.Pid)).ToList();
        var (cwd, files) = ParseLsof(lsofOutput);
        var inPrefix = bottles.Select(b => (b.Slug, Pids: Using(lsofOutput, b.Prefix))).ToList();
        var inHome = Using(lsofOutput, home);

        bool Seen(WineProc p) => cwd.ContainsKey(p.Pid) || files.ContainsKey(p.Pid);   // did lsof tell anything about it?
        string? ServerDir(WineProc p) => ServerDirOf(p.Pid, cwd, files);
        bool Ours(WineProc p) => Under(p.ProgramPath, home) || inHome.Contains(p.Pid);
        string? BottleOf(WineProc p)
        {
            if (ServerDir(p) is { } dir)
                foreach (var b in bottles) if (b.Id is { } id && RunningBottles.ServerDirName(id.Dev, id.Ino) == dir) return b.Slug;
            return inPrefix.Where(b => b.Pids.Contains(p.Pid)).Select(b => b.Slug).FirstOrDefault();
        }

        var servers = wine.Where(p => p.IsServer && !p.IsZombie).ToList();
        var running = servers.Where(p => ServerDir(p) is not null).Select(BottleOf).OfType<string>().ToHashSet();
        // A server whose folder can't be read, or a bottle whose folder id can't: any bottle could be the one it serves.
        var unsure = servers.Any(p => ServerDir(p) is null && (Ours(p) || !Seen(p))) || servers.Count > 0 && bottles.Any(b => b.Id is null);
        var anyServer = servers.Any(p => Ours(p) || BottleOf(p) is not null);

        return wine.Select(p =>
        {
            var bottle = BottleOf(p);
            WineProcInfo Is(bool stray, string reason) => new(p, bottle, stray, reason);
            if (p.IsZombie) return Is(false, "zombie (already dead; only its parent can clear it)");
            if (bottle is not null && running.Contains(bottle)) return Is(false, "running");
            if (bottle is null && !Ours(p)) return Is(false, Seen(p) ? "not Gamey's" : "unknown (its open files can't be read)");
            if (unsure) return Is(false, "can't tell which wineserver it belongs to");
            if (bottle is not null) return Is(true, "its wineserver is gone");
            if (p.IsServer) return Is(true, "wineserver of no known bottle");
            return anyServer ? Is(false, "bottle unknown") : Is(true, "no wineserver running at all");
        }).ToList();
    }

    /// <summary>Lists every Wine process on the Mac with its bottle and stray flag.</summary>
    public static async Task<List<WineProcInfo>> ScanAsync(IEnumerable<Bottle> bottles, string home, CancellationToken ct = default)
    {
        var (wine, lsof) = await ListAsync(ct).ConfigureAwait(false);
        if (wine.Count == 0) return [];
        var list = bottles.Where(b => Directory.Exists(b.Layout.Prefix)).ToList();
        var ids = list.Count == 0 ? [] : await RunningBottles.IdsAsync(list.Select(b => b.Layout.Prefix), ct).ConfigureAwait(false);
        return Classify(wine, list.Select(b => (b.Slug, b.Layout.Prefix, ids.GetValueOrDefault(b.Layout.Prefix))).ToList(), lsof, home,
            new HashSet<int> { Environment.ProcessId });
    }

    private static async Task<(List<WineProc> Wine, string Lsof)> ListAsync(CancellationToken ct)
    {
        var ps = await Proc.RunAsync("/bin/ps", ["-axo", PsColumns], ct: ct).ConfigureAwait(false);
        var wine = Parse(ps.Stdout).Where(IsWine).ToList();
        if (wine.Count == 0) return (wine, "");
        var lsof = await Proc.RunAsync("/usr/sbin/lsof", ["-p", string.Join(',', wine.Select(p => p.Pid)), "-Fpfn"], ct: ct).ConfigureAwait(false);
        return (wine, lsof.Stdout);
    }

    /// <summary>
    /// wineserver -k only reaches processes still connected to it. One that lost its server (an earlier start whose
    /// wineserver went away) keeps running and its window stays open – Petit Planet ended up with two HoYoPlays. These are
    /// the Wine programs, wineservers aside, with files open in one of <paramref name="folders"/> (a prefix, the shared Steam)
    /// or in one of the wineserver folders <paramref name="serverDirs"/> (server-…).
    /// </summary>
    public static IReadOnlyList<int> Leftovers(IEnumerable<WineProc> procs, string lsofOutput, IEnumerable<string> folders, IReadOnlySet<string>? serverDirs = null)
    {
        var pids = folders.SelectMany(f => Using(lsofOutput, f)).ToHashSet();
        var (cwd, files) = ParseLsof(lsofOutput);
        bool OfServer(WineProc p) => serverDirs is not null && ServerDirOf(p.Pid, cwd, files) is { } dir && serverDirs.Contains(dir);
        return procs.Where(p => IsWine(p) && !p.IsServer && !p.IsZombie && (pids.Contains(p.Pid) || OfServer(p))).Select(p => p.Pid).ToList();
    }

    /// <summary>Closes what is left of a stopped bottle (see <see cref="Leftovers"/>). Returns the pids that are gone.</summary>
    public static async Task<IReadOnlyList<int>> KillLeftoversAsync(IReadOnlyList<string> folders, CancellationToken ct = default)
    {
        var (wine, lsof) = await ListAsync(ct).ConfigureAwait(false);
        if (wine.Count == 0) return [];
        // Only a prefix has a wineserver; for the shared Steam there is simply no such folder.
        var ids = await RunningBottles.IdsAsync(folders.Where(Directory.Exists), ct).ConfigureAwait(false);
        var servers = ids.Values.OfType<(ulong Dev, ulong Ino)>().Select(id => RunningBottles.ServerDirName(id.Dev, id.Ino)).ToHashSet();
        return await KillAsync(Leftovers(wine, lsof, folders, servers), ct).ConfigureAwait(false);
    }

    /// <summary>Closes the given processes: SIGTERM, up to two seconds to end, then SIGKILL for whatever is left. Returns the pids that are gone.</summary>
    public static async Task<IReadOnlyList<int>> KillAsync(IEnumerable<int> pids, CancellationToken ct = default)
    {
        var all = pids.Distinct().ToList();
        if (all.Count == 0) return [];
        async Task<List<int>> SignalAsync(string signal, List<int> to, int waitMs)
        {
            await Proc.RunAsync("/bin/kill", [signal, .. to.Select(p => p.ToString(CultureInfo.InvariantCulture))], ct: ct).ConfigureAwait(false);
            for (var waited = 0; waited < waitMs && to.Any(Alive); waited += 100) await Task.Delay(100, ct).ConfigureAwait(false);
            return to.Where(Alive).ToList();
        }
        var left = await SignalAsync("-TERM", all, 2000).ConfigureAwait(false);
        if (left.Count > 0) left = await SignalAsync("-KILL", left, 1000).ConfigureAwait(false);
        return all.Except(left).ToList();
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
