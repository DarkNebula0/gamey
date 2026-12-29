using System.Text.Json;
using Gamey.Core.Bottles;
using Gamey.Core.Util;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Gamey.Core.Storage;

/// <summary>Gamey's own small settings file (settings.yml).</summary>
public sealed class GameySettings
{
    /// <summary>Where bottles, engines, runtimes and downloads live.</summary>
    public string? Home { get; set; }
    /// <summary>The git repository Gamey's own copy of the recipes is cloned from and updated with (empty: the built-in default).</summary>
    public string? RecipeSource { get; set; }
    /// <summary>The branch of that repository (empty: main).</summary>
    public string? RecipeBranch { get; set; }
    /// <summary>The app gets recipe updates by itself when it starts (empty: yes; a new Mac must not keep asking for files that are gone).</summary>
    public bool? AutoUpdate { get; set; }
    /// <summary>The Apple signing identity ARM64 engines are signed with (e.g. "Apple Development: …"). Yours, never in a recipe.</summary>
    public string? CodesignIdentity { get; set; }
    /// <summary>Path of a provisioning profile that grants com.apple.developer.cross-architecture-support (ARM64 engines).</summary>
    public string? ProvisioningProfile { get; set; }
}

public sealed class SettingsStore
{
    private static readonly ISerializer Ser = new SerializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull).Build();
    private static readonly IDeserializer De = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance)
        .IgnoreUnmatchedProperties().Build();

    public string Directory { get; }
    public string FilePath => Path.Combine(Directory, "settings.yml");

    public SettingsStore(string? directory = null)
    {
        Directory = directory
            ?? Environment.GetEnvironmentVariable("GAMEY_SETTINGS_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Gamey");
    }

    public GameySettings Load()
    {
        if (!File.Exists(FilePath)) return new GameySettings();
        try { return De.Deserialize<GameySettings>(File.ReadAllText(FilePath)) ?? new GameySettings(); }
        catch (Exception ex) { throw new BottleException($"Gamey's settings file can't be read ({FilePath}): {ex.Message}"); }
    }

    public void Save(GameySettings settings)
    {
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(FilePath, "# Gamey settings\n" + Ser.Serialize(settings));
    }
}

public sealed record VolumeInfo(string FileSystem, bool CaseSensitive, bool Writable, bool Network, string? Name);

public interface IVolumeProbe
{
    VolumeInfo Probe(string existingPath);
}

/// <summary>Asks macOS (diskutil) about the volume a folder lives on.</summary>
public sealed class DiskutilVolumeProbe : IVolumeProbe
{
    public VolumeInfo Probe(string existingPath)
    {
        // diskutil wants a mount point or device, not any folder: ask df which volume holds the folder.
        var df = Proc.Run("/bin/df", ["-P", existingPath]);
        var m = System.Text.RegularExpressions.Regex.Match(df.Stdout, @"\d+%\s+(?<mount>/.*)$", System.Text.RegularExpressions.RegexOptions.Multiline);
        var mount = df.Ok && m.Success ? m.Groups["mount"].Value.Trim() : existingPath;
        var info = Proc.Run("/usr/sbin/diskutil", ["info", "-plist", mount]);
        if (!info.Ok) throw new BottleException($"Could not look at the drive for '{existingPath}': {info.Tail(2)}");
        var json = Proc.Run("/usr/bin/plutil", ["-convert", "json", "-o", "-", "-"], stdin: info.Stdout);
        if (!json.Ok) throw new BottleException($"Could not read the drive information: {json.Tail(2)}");

        using var doc = JsonDocument.Parse(json.Stdout);
        var r = doc.RootElement;
        string Str(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        bool Bool(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

        var type = Str("FilesystemType").ToLowerInvariant();
        var names = $"{Str("FilesystemName")} {Str("FilesystemUserVisibleName")} {Str("FilePersonality")}".ToLowerInvariant();
        return new VolumeInfo(type, names.Contains("case-sensitive"), Bool("WritableVolume") || Bool("Writable"), Bool("NetworkVolume"), Str("VolumeName"));
    }
}

public static class StorageLocation
{
    public static string DefaultHome() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Gamey");

    /// <summary>GAMEY_HOME, else the saved setting, else the default.</summary>
    public static string Resolve(SettingsStore store, Func<string, string?>? env = null)
    {
        var fromEnv = (env ?? Environment.GetEnvironmentVariable)("GAMEY_HOME");
        if (!string.IsNullOrWhiteSpace(fromEnv)) return Path.GetFullPath(fromEnv);
        var saved = store.Load().Home;
        return string.IsNullOrWhiteSpace(saved) ? DefaultHome() : Path.GetFullPath(saved);
    }

    /// <summary>
    /// True on a first start: no folder was ever chosen (nothing saved, no GAMEY_HOME), so the app should ask where to keep
    /// bottles, engines and downloads instead of quietly using the default.
    /// </summary>
    public static bool NeedsChoice(SettingsStore store, Func<string, string?>? env = null) =>
        string.IsNullOrWhiteSpace((env ?? Environment.GetEnvironmentVariable)("GAMEY_HOME")) && string.IsNullOrWhiteSpace(store.Load().Home);

    /// <summary>Free space on the drive holding a folder (or the nearest existing parent), or null when it can't be told.</summary>
    public static long? FreeBytes(string path)
    {
        try
        {
            var existing = path;
            while (!string.IsNullOrEmpty(existing) && !Directory.Exists(existing)) existing = Path.GetDirectoryName(existing);
            return string.IsNullOrEmpty(existing) ? null : new DriveInfo(existing).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The drives a person would call a drive: mounted in /Volumes, connected to this Mac and shown in the Finder. macOS's own
    /// hidden volumes (Recovery) and network folders are left out.
    /// </summary>
    public static IReadOnlyList<string> ExternalDrives() => ParseMounts(Proc.Run("/sbin/mount", []).Stdout);

    /// <summary>Lines like "/dev/disk7s1 on /Volumes/Games (apfs, local, nodev, journaled)".</summary>
    public static IReadOnlyList<string> ParseMounts(string mount)
    {
        var drives = new List<string>();
        foreach (var line in mount.Split('\n'))
        {
            var (at, open) = (line.IndexOf(" on /Volumes/", StringComparison.Ordinal), line.LastIndexOf(" (", StringComparison.Ordinal));
            if (at < 0 || open < at) continue;
            var flags = line[(open + 2)..].TrimEnd(')', '\r', ' ').Split(',', StringSplitOptions.TrimEntries);
            if (flags.Contains("local") && !flags.Contains("nobrowse") && !flags.Contains("read-only")) drives.Add(line[(at + " on ".Length)..open]);
        }
        return drives;
    }

    /// <summary>Everything that would make this folder a bad home. Empty means fine.</summary>
    public static IReadOnlyList<string> Problems(string home, IVolumeProbe? probe = null)
    {
        var problems = new List<string>();
        if (!Path.IsPathRooted(home)) return ["The storage folder must be a full path, like /Volumes/MyDrive/Gamey."];
        home = Path.GetFullPath(home);

        const string volumes = "/Volumes/";
        if (home.StartsWith(volumes, StringComparison.Ordinal))
        {
            var name = home[volumes.Length..].Split('/')[0];
            // An unplugged drive can leave its folder in /Volumes behind (owned by root, nothing mounted): that is not the drive.
            if (name.Length == 0 || !Directory.Exists(volumes + name) || !IsMountPoint(volumes + name))
                return [$"The drive '{name}' isn't connected. Connect it, or choose another storage folder."];
        }
        if (home.Contains("/Library/Mobile Documents/") || home.Contains("com~apple~CloudDocs"))
            return ["iCloud folders aren't supported: files may be moved off the Mac while the game runs."];

        // Never create a missing parent: an unplugged drive must not turn into a stray folder on the Mac.
        var existing = Directory.Exists(home) ? home : Path.GetDirectoryName(home);
        if (existing is null || !Directory.Exists(existing))
            return [$"The folder '{Path.GetDirectoryName(home)}' doesn't exist. Create it first (Gamey won't create missing parent folders)."];

        VolumeInfo v;
        try { v = (probe ?? new DiskutilVolumeProbe()).Probe(existing); }
        catch (BottleException ex) { problems.Add(ex.Message); return problems; }

        if (v.Network) problems.Add("Network drives aren't supported. Use a drive connected to this Mac.");
        if (v.FileSystem is not ("apfs" or "hfs"))
            problems.Add($"The drive is formatted as '{v.FileSystem}'. Use APFS or Mac OS Extended.");
        if (v.CaseSensitive)
            problems.Add("The drive is case-sensitive, which Windows programs don't expect. Add a regular APFS volume on that drive and use it.");
        if (!v.Writable) problems.Add("The drive is read-only.");
        return problems;
    }

    /// <summary>Checks the folder and creates it (one level only). Throws a readable error when unusable.</summary>
    public static string EnsureUsable(string home, IVolumeProbe? probe = null)
    {
        var problems = Problems(home, probe);
        if (problems.Count > 0) throw new BottleException(string.Join("\n", problems));
        try { Directory.CreateDirectory(home); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BottleException($"Gamey can't use the storage folder '{home}': {ex.Message} Is the drive connected? Or choose another storage folder.");
        }
        return Path.GetFullPath(home);
    }

    /// <summary>
    /// Whether a folder is where a drive is mounted: it sits on another device than its parent folder. A folder left in
    /// /Volumes by an unplugged drive is on the Mac's own disk, like /Volumes itself. When it can't be told, it counts as one.
    /// </summary>
    public static bool IsMountPoint(string folder)
    {
        var full = Path.GetFullPath(folder).TrimEnd('/');
        if (full.Length == 0) return true;   // "/"
        var parent = Path.GetDirectoryName(full) ?? "/";
        var r = Proc.Run("/usr/bin/stat", ["-f", "%d", full, parent]);
        var devices = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return !r.Ok || devices.Length != 2 || devices[0] != devices[1];
    }
}
