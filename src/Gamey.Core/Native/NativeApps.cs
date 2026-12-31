using System.Text.RegularExpressions;
using System.Xml.Linq;
using Gamey.Core.Bottles;
using Gamey.Core.Util;

namespace Gamey.Core.Native;

/// <summary>A Mac app on this Mac: its .app folder, the folder its program lies in, and whether it is an iPad app (which runs on Apple silicon Macs too).</summary>
public sealed record NativeApp(string BundleId, string Path, string Executable, bool FromIPad);

/// <summary>
/// Mac apps by bundle id: where they are, starting them, whether they run, asking them to quit. Gamey never changes,
/// moves or deletes them; they belong to the store they came from.
/// </summary>
public class NativeApps
{
    /// <summary>The one Gamey uses: it remembers where apps were found. Replaceable for tests.</summary>
    public static NativeApps Shared { get; set; } = new();

    /// <summary>The folders apps are looked for in when Spotlight doesn't know them (it can be switched off).</summary>
    public IReadOnlyList<string> Folders { get; init; } =
        ["/Applications", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications")];

    /// <summary>Runs a Mac program; replaceable for tests.</summary>
    public Func<string, IReadOnlyList<string>, CancellationToken, Task<ProcResult>> Run { get; init; } =
        (file, args, ct) => Proc.RunAsync(file, args, ct: ct);

    private static readonly Regex BundleIdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9-]*(\.[A-Za-z0-9_-]+)+$");
    public static bool IsBundleId(string? id) => id is { Length: < 156 } && BundleIdPattern.IsMatch(id);

    private readonly Dictionary<string, string> _known = new();

    /// <summary>The app, or null while it isn't installed. An app the App Store still downloads doesn't count: its program is missing.</summary>
    public async Task<NativeApp?> FindAsync(string bundleId, CancellationToken ct = default)
    {
        if (!IsBundleId(bundleId)) return null;
        string? known;
        lock (_known) known = _known.GetValueOrDefault(bundleId);
        if (known is not null && Read(known, bundleId) is { } same) return same;

        // The folders first: reading them is quicker than asking Spotlight, and it is where nearly every app is.
        var app = Folders.SelectMany(Apps).Select(p => Read(p, bundleId)).FirstOrDefault(a => a is not null);
        if (app is null)
        {
            var r = await Run("/usr/bin/mdfind", [$"kMDItemCFBundleIdentifier == '{bundleId}'"], ct).ConfigureAwait(false);
            app = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => p.EndsWith(".app", StringComparison.Ordinal) && !p.Contains("/.Trash")).Select(p => Read(p, bundleId)).FirstOrDefault(a => a is not null);
        }
        lock (_known) if (app is null) _known.Remove(bundleId); else _known[bundleId] = app.Path;
        return app;
    }

    private static IEnumerable<string> Apps(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder, "*.app") : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Reads a .app folder. A Mac app has Contents/Info.plist; an iPad app from the App Store has a Wrapper folder with the
    /// real app in it, and so has the placeholder the App Store shows while it downloads any app. Null when it isn't complete, or isn't the app asked for.
    /// </summary>
    public static NativeApp? Read(string app, string? bundleId = null)
    {
        try
        {
            var contents = System.IO.Path.Combine(app, "Contents");
            if (File.Exists(System.IO.Path.Combine(contents, "Info.plist")))
                return Read(app, System.IO.Path.Combine(contents, "Info.plist"), System.IO.Path.Combine(contents, "MacOS"), false, bundleId);
            var wrapper = System.IO.Path.Combine(app, "Wrapper");
            if (!Directory.Exists(wrapper) || Directory.GetDirectories(wrapper, "*.app").FirstOrDefault() is not { } inner) return null;
            return Read(app, System.IO.Path.Combine(inner, "Info.plist"), inner, true, bundleId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException) { return null; }
    }

    private static NativeApp? Read(string app, string plist, string programs, bool fromIPad, string? wanted)
    {
        if (!File.Exists(plist)) return null;
        // Both kinds of plist hold the id as plain ASCII, so most apps are ruled out without starting plutil.
        if (wanted is not null && File.ReadAllBytes(plist).AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(wanted)) < 0) return null;
        var values = Plist(plist);
        if (values.GetValueOrDefault("CFBundleIdentifier") is not { Length: > 0 } id || values.GetValueOrDefault("CFBundleExecutable") is not { Length: > 0 } name || wanted is not null && id != wanted) return null;
        var program = System.IO.Path.Combine(programs, name);
        return File.Exists(program) ? new NativeApp(id, app, program, fromIPad) : null;
    }

    /// <summary>The top-level texts of an Info.plist. Most are binary, so plutil turns them into XML first.</summary>
    private static Dictionary<string, string> Plist(string file)
    {
        var head = new byte[6];
        using (var f = File.OpenRead(file)) f.ReadAtLeast(head, 6, throwOnEndOfStream: false);
        var text = head.AsSpan().SequenceEqual("bplist"u8)
            ? Proc.Run("/usr/bin/plutil", ["-convert", "xml1", "-o", "-", "--", file]).Stdout : File.ReadAllText(file);
        var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null };
        using var reader = System.Xml.XmlReader.Create(new StringReader(text), settings);
        var values = new Dictionary<string, string>();
        foreach (var key in XDocument.Load(reader).Root?.Element("dict")?.Elements("key") ?? [])
            if (key.ElementsAfterSelf().FirstOrDefault() is { Name.LocalName: "string" } v) values[key.Value] = v.Value;
        return values;
    }

    /// <summary>What starts the app: macOS' own `open`, with the settings as its environment.</summary>
    public static IReadOnlyList<string> OpenArguments(NativeApp app, IReadOnlyDictionary<string, string> environment, IReadOnlyList<string> arguments)
    {
        var list = new List<string> { "-a", app.Path };
        foreach (var (k, v) in environment.OrderBy(e => e.Key, StringComparer.Ordinal)) { list.Add("--env"); list.Add($"{k}={v}"); }
        if (arguments.Count > 0) { list.Add("--args"); list.AddRange(arguments); }
        return list;
    }

    public async Task StartAsync(NativeApp app, IReadOnlyDictionary<string, string> environment, IReadOnlyList<string> arguments, CancellationToken ct = default)
    {
        var r = await Run("/usr/bin/open", OpenArguments(app, environment, arguments), ct).ConfigureAwait(false);
        if (!r.Ok) throw new BottleException($"macOS couldn't open {System.IO.Path.GetFileName(app.Path)}: {r.Tail(2)}");
    }

    /// <summary>The process ids of the app's own program.</summary>
    public async Task<IReadOnlyList<int>> PidsAsync(NativeApp app, CancellationToken ct = default) =>
        Pids((await Run("/bin/ps", ["-axww", "-o", "pid=,comm="], ct).ConfigureAwait(false)).Stdout, app);

    public static IReadOnlyList<int> Pids(string ps, NativeApp app)
    {
        var list = new List<int>();
        foreach (var line in ps.Split('\n'))
        {
            var t = line.Trim();
            var space = t.IndexOf(' ');
            if (space <= 0 || !int.TryParse(t[..space], out var pid)) continue;
            var program = t[(space + 1)..].Trim();
            if (program == app.Executable || program == "/private" + app.Executable || app.Executable == "/private" + program) list.Add(pid);
        }
        return list;
    }

    // NSRunningApplication.terminate is what Quit in the Dock does: the app may save and may ask. Never a kill.
    private const string QuitScript = "ObjC.import('AppKit'); function run(a) { const p = $.NSRunningApplication.runningApplicationWithProcessIdentifier(parseInt(a[0])); return p.isNil() ? 'gone' : String(p.terminate); }";

    /// <summary>Asks the app to quit, like Quit in the Dock, and waits up to <paramref name="patience"/>. False: it is still open.</summary>
    public async Task<bool> QuitAsync(NativeApp app, TimeSpan? patience = null, CancellationToken ct = default)
    {
        var pids = await PidsAsync(app, ct).ConfigureAwait(false);
        foreach (var pid in pids) await Run("/usr/bin/osascript", ["-l", "JavaScript", "-e", QuitScript, pid.ToString()], ct).ConfigureAwait(false);
        var until = DateTime.UtcNow + (patience ?? TimeSpan.FromSeconds(10));
        while (pids.Count > 0)
        {
            pids = await PidsAsync(app, ct).ConfigureAwait(false);
            if (pids.Count == 0 || DateTime.UtcNow >= until) break;
            await Task.Delay(400, ct).ConfigureAwait(false);
        }
        return pids.Count == 0;
    }

    /// <summary>The page of a game in the App Store app.</summary>
    public static string AppStoreLink(string appId) => $"macappstore://apps.apple.com/app/id{appId}";

    public async Task OpenAppStoreAsync(string appId, CancellationToken ct = default)
    {
        if (Recipes.Stores.Find(Recipes.Stores.AppStore)?.IsId(appId) != true) throw new BottleException($"'{appId}' is not an App Store id.");
        var r = await Run("/usr/bin/open", [AppStoreLink(appId)], ct).ConfigureAwait(false);
        if (!r.Ok) throw new BottleException($"The App Store couldn't be opened: {r.Tail(2)}");
    }
}
