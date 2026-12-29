using Gamey.Core.Util;

namespace Gamey.Core.Engines;

/// <summary>Who takes care of a missing prerequisite.</summary>
public enum PrerequisiteFix
{
    /// <summary>Nothing to do: it is there.</summary>
    None,
    /// <summary>Gamey installs it itself during the build (a tool listed under the engine's dependencies).</summary>
    GameyInstalls,
    /// <summary>Apple's Command Line Tools (compiler, macOS SDK, make, flex, m4, git): macOS's own installer dialog.</summary>
    CommandLineTools,
    /// <summary>Rosetta: macOS's installer, asks for an administrator password.</summary>
    Rosetta,
    /// <summary>The disk needs more free space; only the person can decide what to delete.</summary>
    FreeSpace,
}

/// <summary>One line of "can this Mac build the engine?" in plain words.</summary>
public sealed record Prerequisite(string Title, bool Ok, string Detail, PrerequisiteFix Fix)
{
    /// <summary>The build can't start until the person fixes this one (Gamey's own installs don't block).</summary>
    public bool Blocks => !Ok && Fix is not PrerequisiteFix.GameyInstalls;
}

/// <summary>
/// What an engine build needs on this Mac, sorted into what Gamey installs by itself and what needs the person
/// (one button each in the app). Builds on <see cref="EngineDoctor"/>; looks, never installs.
/// </summary>
public sealed class EngineReadiness
{
    /// <summary>Work folder, libraries, tools and the finished engine take about 6 GB; the compiler cache grows on top.</summary>
    public const long NeededFreeBytes = 10L * 1024 * 1024 * 1024;

    private static readonly HashSet<string> FromCommandLineTools = ["flex", "make", "m4", "git", "clang"];

    private readonly string _home;
    private readonly IToolProbe _probe;
    private readonly Func<bool> _sdkInstalled;
    private readonly Func<string, long> _freeBytes;

    public EngineReadiness(string home, IToolProbe? probe = null, Func<bool>? sdkInstalled = null, Func<string, long>? freeBytes = null)
    {
        _home = home;
        _probe = probe ?? new SystemToolProbe(home);
        _sdkInstalled = sdkInstalled ?? SdkInstalled;
        _freeBytes = freeBytes ?? FreeBytes;
    }

    public static bool SdkInstalled()
    {
        // Without the tools xcrun itself opens macOS's install window, and this only looks: ask xcode-select first, it never does.
        if (!Proc.Run("/usr/bin/xcode-select", ["-p"]).Ok) return false;
        var r = Proc.Run("/usr/bin/xcrun", ["--sdk", "macosx", "--show-sdk-path"]);
        return r.Ok && !string.IsNullOrWhiteSpace(r.Stdout);
    }

    private static long FreeBytes(string path)
    {
        Directory.CreateDirectory(path);
        return new DriveInfo(Path.GetFullPath(path)).AvailableFreeSpace;
    }

    /// <param name="alreadyBuilt">The finished engine is there: nothing to build, so nothing is needed.</param>
    public IReadOnlyList<Prerequisite> Check(EngineDefinition engine, bool alreadyBuilt = false)
    {
        if (alreadyBuilt) return [];
        var list = new List<Prerequisite>();
        var sdk = _sdkInstalled();
        list.Add(sdk
            ? new("Apple's Command Line Tools", true, "Installed (compiler and macOS SDK).", PrerequisiteFix.None)
            : new("Apple's Command Line Tools", false, "Needed to build Wine: Apple's compiler and the macOS SDK. macOS installs them for free (about 1 GB).", PrerequisiteFix.CommandLineTools));

        var tools = engine.Dependencies.Where(d => d.Role == "tool").Select(d => d.Name ?? "").ToHashSet();
        foreach (var c in new EngineDoctor(_home, _probe).Check(engine))
        {
            var name = c.Need.Split(' ')[0];
            if (name == "rosetta")
            {
                list.Add(c.Ok
                    ? new("Rosetta", true, "Installed.", PrerequisiteFix.None)
                    : new("Rosetta", false, "Wine runs as an Intel program, so it needs Apple's Rosetta. macOS asks for your password to install it.", PrerequisiteFix.Rosetta));
                continue;
            }
            if (c.Ok) continue;   // the tools that are there aren't worth a line each
            var bySelf = tools.Contains(name) || name == "mingw" && tools.Contains("llvm-mingw");
            if (bySelf)
                list.Add(new($"{name} (build tool)", false, "Gamey downloads and installs it into its own folder during the build.", PrerequisiteFix.GameyInstalls));
            else if (FromCommandLineTools.Contains(name) && !sdk)
                continue;   // comes with the Command Line Tools, which are already on the list
            else
                list.Add(new($"{name} (build tool)", false, c.Detail + (c.Hint is null ? "" : $" ({c.Hint})"),
                    FromCommandLineTools.Contains(name) ? PrerequisiteFix.CommandLineTools : PrerequisiteFix.None));
        }

        var free = _freeBytes(_home);
        list.Add(free >= NeededFreeBytes
            ? new("Disk space", true, $"{free / (1024 * 1024 * 1024)} GB free.", PrerequisiteFix.None)
            : new("Disk space", false, $"Only {free / (1024 * 1024 * 1024)} GB free where Gamey keeps its files; building needs about {NeededFreeBytes / (1024 * 1024 * 1024)} GB. Free some space or choose another storage folder.", PrerequisiteFix.FreeSpace));
        return list;
    }

    /// <summary>Whether Intel programs run on this Mac.</summary>
    public static bool RosettaInstalled() => Proc.Run("/usr/bin/arch", ["-x86_64", "/usr/bin/true"]).Ok;

    /// <summary>
    /// Opens macOS's own "install the Command Line Tools" dialog and waits until the person has finished it
    /// (polls every 5 s, at most an hour). True once the SDK is there.
    /// </summary>
    public static async Task<bool> InstallCommandLineToolsAsync(Action<string>? status = null, CancellationToken ct = default)
    {
        if (SdkInstalled()) return true;
        await Proc.RunAsync("/usr/bin/xcode-select", ["--install"], ct: ct).ConfigureAwait(false);
        status?.Invoke("macOS shows a window to install the Command Line Tools: press Install and wait until it is done.");
        var until = DateTime.UtcNow.AddHours(1);
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (SdkInstalled()) return true;
        }
        return false;
    }

    /// <summary>Installs Rosetta through macOS's software update; macOS asks for an administrator password. True when it works afterwards.</summary>
    public static async Task<bool> InstallRosettaAsync(CancellationToken ct = default)
    {
        const string script = "do shell script \"/usr/sbin/softwareupdate --install-rosetta --agree-to-license\" with administrator privileges";
        await Proc.RunAsync("/usr/bin/osascript", ["-e", script], ct: ct).ConfigureAwait(false);
        return RosettaInstalled();
    }
}

/// <summary>An IProgress that calls its handler right away, in order, on the reporting thread (Progress&lt;T&gt; posts later).</summary>
public sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    private readonly object _gate = new();
    public void Report(T value) { lock (_gate) handler(value); }
}
