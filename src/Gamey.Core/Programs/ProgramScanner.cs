namespace Gamey.Core.Programs;

/// <summary>A Windows program found inside a bottle's prefix.</summary>
public sealed record InstalledProgram(string Name, string WindowsPath, string Arguments, string Source)
{
    public IReadOnlyList<string> ArgumentList => ArgumentSplitter.Split(Arguments);
}

public static class ArgumentSplitter
{
    /// <summary>Splits on spaces, keeping "quoted parts" together (quotes removed).</summary>
    public static IReadOnlyList<string> Split(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var cur = new System.Text.StringBuilder(); var quoted = false; var any = false;
        foreach (var c in text)
        {
            if (c == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(c) && !quoted) { if (any || cur.Length > 0) result.Add(cur.ToString()); cur.Clear(); any = false; }
            else cur.Append(c);
        }
        if (any || cur.Length > 0) result.Add(cur.ToString());
        return result;
    }
}

/// <summary>
/// Finds what is installed in a prefix, the way Linux Bottles does: Start Menu and Desktop shortcuts first (they have the
/// proper names and arguments), then the .exe files in Program Files that no shortcut covers. Wine's own default programs
/// (Internet Explorer, Wordpad …) and obvious helpers (uninstallers, crash reporters) are left out.
/// </summary>
public static class ProgramScanner
{
    private static readonly string[] WineDefaults =
        ["Windows Media Player", "Internet Explorer", "Windows NT", "Common Files", "Windows Defender", "Windows Mail", "Windows Photo Viewer", "Microsoft.NET", "Uninstall Information"];
    private static readonly string[] HelperWords =
        ["unins", "uninstall", "crash", "error", "helper", "updater", "update", "vc_redist", "dxsetup", "setup", "installer", "agent", "notifier", "sessionmonitor"];

    public static IReadOnlyList<InstalledProgram> Scan(string prefix)
    {
        var driveC = Path.Combine(prefix, "drive_c");
        var found = new List<InstalledProgram>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var linkedExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // exes a shortcut already covers

        foreach (var dir in ShortcutDirs(driveC))
            foreach (var lnk in Safe(() => Directory.EnumerateFiles(dir, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })))
            {
                var info = LnkParser.TryParse(File.ReadAllBytes(lnk));
                if (info?.Target is not { } target || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                var name = Path.GetFileNameWithoutExtension(lnk);
                if (IsHelper(name) || IsHelper(Path.GetFileNameWithoutExtension(target.Replace('\\', '/'))) || InWineDefaults(target)) continue;
                var unix = ToUnixPath(prefix, target);
                if (unix is null || !File.Exists(unix)) continue;
                linkedExes.Add(unix);
                if (seen.Add(unix + "|" + info.Arguments)) found.Add(new InstalledProgram(name, target, info.Arguments ?? "", "Start menu"));
            }

        foreach (var root in new[] { "Program Files", "Program Files (x86)" })
        {
            var top = Path.Combine(driveC, root);
            if (!Directory.Exists(top)) continue;
            foreach (var app in Safe(() => Directory.EnumerateDirectories(top)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (WineDefaults.Any(w => string.Equals(Path.GetFileName(app), w, StringComparison.OrdinalIgnoreCase))) continue;
                foreach (var exe in Safe(() => Directory.EnumerateFiles(app, "*.exe", new EnumerationOptions { MaxRecursionDepth = 1, RecurseSubdirectories = true, IgnoreInaccessible = true })))
                {
                    var file = Path.GetFileNameWithoutExtension(exe);
                    if (IsHelper(file) || linkedExes.Contains(exe)) continue;
                    found.Add(new InstalledProgram(file, ToWindowsPath(driveC, exe), "", "Program Files"));
                }
            }
        }
        return found;
    }

    private static IEnumerable<string> ShortcutDirs(string driveC)
    {
        var all = new List<string> { Path.Combine(driveC, "ProgramData", "Microsoft", "Windows", "Start Menu"), Path.Combine(driveC, "users", "Public", "Desktop") };
        var users = Path.Combine(driveC, "users");
        if (Directory.Exists(users))
            foreach (var u in Directory.GetDirectories(users))
                all.Add(Path.Combine(u, "AppData", "Roaming", "Microsoft", "Windows", "Start Menu"));   // not the user's Desktop: Wine links that to the Mac's own
        return all.Where(Directory.Exists);
    }

    private static bool IsHelper(string name) => HelperWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
    private static bool InWineDefaults(string winPath) => WineDefaults.Any(w => winPath.Contains(w, StringComparison.OrdinalIgnoreCase));
    private static IEnumerable<string> Safe(Func<IEnumerable<string>> f) { try { return f().ToList(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; } }

    /// <summary>C:\Foo\bar.exe → &lt;prefix&gt;/drive_c/Foo/bar.exe (any letter case); Z:\ is the Mac's own disk.</summary>
    public static string? ToUnixPath(string prefix, string windowsPath)
    {
        if (windowsPath.Length < 3 || windowsPath[1] != ':') return null;
        var drive = char.ToLowerInvariant(windowsPath[0]);
        var current = drive == 'z' ? "/" : Path.Combine(prefix, $"drive_{drive}");
        foreach (var part in windowsPath[2..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Directory.Exists(current)) return null;
            // look the name up in the folder: the disk may ignore letter case (APFS does), but the path we hand back should have the real spelling
            var entries = Safe(() => Directory.EnumerateFileSystemEntries(current)).ToList();
            current = entries.FirstOrDefault(e => Path.GetFileName(e) == part)
                ?? entries.FirstOrDefault(e => string.Equals(Path.GetFileName(e), part, StringComparison.OrdinalIgnoreCase))
                ?? Path.Combine(current, part);
        }
        return current;
    }

    public static string ToWindowsPath(string driveC, string unixPath) => "C:\\" + Path.GetRelativePath(driveC, unixPath).Replace('/', '\\');
}
