using Gamey.Core.Util;

namespace Gamey.Core.Bottles;

/// <summary>
/// The <c>controller</c> feature: Nokcandu's controller helper inside a bottle. Nokcandu has no virtual device; it loads a helper
/// (<c>nokcandu-rawmouse.dylib</c>) into the game and into Wine's controller driver, and that helper reads its profile from the
/// folder it was loaded from. So the bottle gets its own <c>nokcandu</c> folder with a copy of the helper from the installed
/// Nokcandu.app and a <c>pad-map</c> profile. Nothing of Nokcandu is built or shipped by Gamey.
/// </summary>
public static class ControllerHelper
{
    public const string Feature = "controller";
    public const string HelperFile = "nokcandu-rawmouse.dylib";
    public const string InstallHint = "Install Nokcanlaunch (https://github.com/seastwood/Nokcanlaunch/releases; Nokcandu itself has the helper only up to 0.16.11), or name the app with GAMEY_NOKCANDU_APP. To play with a controller without either, use the feature gamepad.";

    public static bool Uses(BottleSettings settings) => settings.Features.Any(f => f.Name == Feature);

    /// <summary>The bottle's own folder the helper is loaded from; the helper reads and writes its files next to itself.</summary>
    public static string StateDir(BottleLayout layout) => Path.Combine(layout.Root, StateDirName);
    public const string StateDirName = "nokcandu";

    /// <summary>The first app that has the helper: <paramref name="explicitApp"/>, then Nokcanlaunch (its home since 0.17) and Nokcandu in ~/Applications, then in /Applications.</summary>
    public static string? FindApp(string? explicitApp, string? userHome = null, string systemApplications = "/Applications")
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitApp)) candidates.Add(explicitApp);
        candidates.AddRange(Installed(["Nokcanlaunch.app", "Nokcandu.app"], userHome, systemApplications));
        return candidates.FirstOrDefault(c => File.Exists(HelperIn(c)));
    }

    private static IEnumerable<string> Installed(string[] names, string? userHome, string systemApplications) =>
        from folder in new[] { Path.Combine(userHome ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications"), systemApplications }
        from name in names
        select Path.Combine(folder, name);

    public static string HelperIn(string app) => Path.Combine(app, "Contents", "Resources", HelperFile);

    /// <summary>What the profile says when the user has none of their own: only which controller the game is shown (Nokcandu's minimal pad-map).</summary>
    public static string MinimalProfile(string present) => $"nokpad 1\npresent {present}\n";

    /// <summary>The pad type from the feature's options (<c>GAMEY_CONTROLLER_PRESENT</c>); the Xbox layout when none is chosen.</summary>
    public static string Present(BottleSettings settings) =>
        settings.Environment.TryGetValue("GAMEY_CONTROLLER_PRESENT", out var p) && p is "xbox" or "ds4" or "switchpro" ? p : "xbox";

    /// <summary>
    /// Puts the helper and the profile into the bottle's folder (only what changed). A profile Nokcandu.app compiled can be
    /// kept as <c>pad-map.user</c> in that folder; it is used instead of the minimal one. Returns a note for the start, or null.
    /// Throws when neither an app nor the bottle has the helper.
    /// </summary>
    public static string? Prepare(BottleLayout layout, BottleSettings settings, string? userHome = null, string systemApplications = "/Applications")
    {
        settings.Environment.TryGetValue("GAMEY_NOKCANDU_APP", out var optionApp);
        var explicitApp = Environment.GetEnvironmentVariable("GAMEY_NOKCANDU_APP") ?? optionApp;
        var app = FindApp(explicitApp, userHome, systemApplications);
        var dir = StateDir(layout);
        // Without an app that has it the bottle's own copy goes on working: updating Nokcandu to 0.17 took the helper away.
        if (app is null && !File.Exists(Path.Combine(dir, HelperFile)))
            throw new BottleException($"The controller feature needs Nokcandu's helper, which wasn't found. {InstallHint}");
        Directory.CreateDirectory(dir);
        if (app is not null) CopyIfChanged(HelperIn(app), Path.Combine(dir, HelperFile));

        var profile = Path.Combine(dir, "pad-map.user");
        var text = File.Exists(profile) ? File.ReadAllText(profile) : MinimalProfile(Present(settings));
        var target = Path.Combine(dir, "pad-map");
        if (!File.Exists(target) || File.ReadAllText(target) != text) File.WriteAllText(target, text);

        // The bottle's own off switch is ours to clear; the global one belongs to Nokcandu.app's user.
        var off = Path.Combine(dir, "pad-driver-off");
        if (File.Exists(off)) File.Delete(off);
        var globalOff = Path.Combine(userHome ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "Application Support", "Nokcandu", "controller-profiles-off");
        return File.Exists(globalOff) ? $"controller: Nokcandu's controller profiles are switched off for this user ({globalOff}); remove that file to use them." : null;
    }

    /// <summary>Takes the bottle's helper out of an environment (other inserted libraries stay).</summary>
    public static void LeaveOut(Dictionary<string, string> env, BottleLayout layout)
    {
        if (!env.TryGetValue(BottleSettings.InsertLibraries, out var list)) return;
        var rest = list.Split(':').Where(l => !l.StartsWith(StateDir(layout) + "/", StringComparison.Ordinal)).ToList();
        if (rest.Count > 0) env[BottleSettings.InsertLibraries] = string.Join(':', rest);
        else env.Remove(BottleSettings.InsertLibraries);
    }

    /// <summary>Opens Nokcandu.app in the background (keys and mouse from a controller, rumble) when the feature's open-app option is on.</summary>
    public static async Task OpenAppAsync(BottleSettings settings, string? userHome = null, string systemApplications = "/Applications", CancellationToken ct = default)
    {
        if (!settings.Environment.ContainsKey("GAMEY_CONTROLLER_OPEN_APP")) return;
        settings.Environment.TryGetValue("GAMEY_NOKCANDU_APP", out var optionApp);
        // Nokcandu itself, not the launcher that only brings the helper.
        var app = Installed(["Nokcandu.app"], userHome, systemApplications).FirstOrDefault(Directory.Exists) ?? FindApp(Environment.GetEnvironmentVariable("GAMEY_NOKCANDU_APP") ?? optionApp, userHome, systemApplications);
        if (app is null) return;
        await Proc.RunAsync("/usr/bin/open", ["-g", app], ct: ct).ConfigureAwait(false);
    }

    private static void CopyIfChanged(string source, string dest)
    {
        if (File.Exists(dest) && new FileInfo(dest).Length == new FileInfo(source).Length
            && File.ReadAllBytes(dest).AsSpan().SequenceEqual(File.ReadAllBytes(source))) return;
        var tmp = dest + ".gamey-new";
        File.Copy(source, tmp, overwrite: true);
        File.Move(tmp, dest, overwrite: true);
    }
}
