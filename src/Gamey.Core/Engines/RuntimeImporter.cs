using Gamey.Core.Bottles;
using Gamey.Core.Util;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Gamey.Core.Engines;

public sealed class CopyRule
{
    public string? From { get; set; }
    public string? To { get; set; }
}

public sealed class RuntimeDownload
{
    public string? Type { get; set; }
    public string? Url { get; set; }
    public string? VolumeName { get; set; }
    /// <summary>The file name the download has when it lands in the Downloads folder (type "login" and "manual").</summary>
    public string? File { get; set; }
    public string? Sha256 { get; set; }
    public List<string> Steps { get; set; } = new();
}

public sealed class RuntimeOption
{
    public string? Description { get; set; }
    /// <summary>Windows DLLs from the runtime that get put into the bottle when the option is on (64-bit ones into system32, 32-bit ones into syswow64).</summary>
    public List<string> Dlls { get; set; } = new();
}

public sealed class RuntimeVersion
{
    /// <summary>"engine": the files must live inside Wine's library folder (Gamey makes a copy of the engine for bottles that use it). Default: the bottle's system32.</summary>
    public string? Into { get; set; }
    public Dictionary<string, RuntimeOption> Options { get; set; } = new();
    public RuntimeDownload? Download { get; set; }
    /// <summary>Disk images inside the disk image, opened one after the other before the files are copied (Apple wraps the toolkit twice).</summary>
    public List<string> Open { get; set; } = new();
    public List<CopyRule> Copy { get; set; } = new();
}

public sealed class RuntimeDefinition
{
    public string? Name { get; set; }
    public Dictionary<string, RuntimeVersion> Versions { get; set; } = new();

    private static readonly IDeserializer De = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance).IgnoreUnmatchedProperties().Build();

    public static RuntimeDefinition Load(string path) => De.Deserialize<RuntimeDefinition>(File.ReadAllText(path)) ?? new RuntimeDefinition();
}

public sealed record ImportResult(string Dir, IReadOnlyList<string> Files);

/// <summary>Where imported runtimes live: runtimes/&lt;name&gt;/&lt;version&gt;/.</summary>
public sealed class RuntimeStore
{
    public string Root { get; }
    public RuntimeStore(string home) => Root = Path.Combine(home, "runtimes");
    public string DirFor(string name, string version) => Path.Combine(Root, name, version);
    public bool IsImported(string name, string version) => File.Exists(Path.Combine(DirFor(name, version), "runtime.yml"));
}

/// <summary>
/// Brings a bring-your-own runtime (Apple's D3DMetal) into Gamey's runtime store from a disk image or a folder,
/// copying exactly the files the runtime's recipe lists. Nothing is bundled or downloaded from Apple.
/// </summary>
public sealed class RuntimeImporter
{
    private readonly string _home;
    private readonly string _recipesRoot;

    public RuntimeImporter(string home, string recipesRoot) { _home = home; _recipesRoot = recipesRoot; }

    public async Task<ImportResult> ImportAsync(string runtimeName, string version, string source, CancellationToken ct = default)
    {
        var file = Path.Combine(_recipesRoot, "runtimes", runtimeName + ".yml");
        if (!File.Exists(file)) throw new BottleException($"There is no runtime called '{runtimeName}'.");
        var def = RuntimeDefinition.Load(file);
        if (!def.Versions.TryGetValue(version, out var ver))
            throw new BottleException($"{runtimeName} has no version '{version}'. Available versions: {string.Join(", ", def.Versions.Keys)}");
        if (ver.Copy.Count == 0) throw new BottleException($"{runtimeName} {version} doesn't list any files to copy.");
        if (!File.Exists(source) && !Directory.Exists(source)) throw new BottleException($"'{source}' doesn't exist.");

        var mounts = new List<string>();
        string? unpacked = null;
        try
        {
            var root = source;
            if (File.Exists(source))
            {
                var isTar = TarSuffixes.Any(x => source.EndsWith(x, StringComparison.OrdinalIgnoreCase));
                if (!isTar && !source.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
                    throw new BottleException("Give me a .dmg disk image, a .tar archive or the folder that holds the files.");
                if (ver.Download?.Sha256 is { Length: > 0 } expected && !(await Sha256Async(source, ct)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new BottleException($"'{Path.GetFileName(source)}' isn't the file {runtimeName}.yml expects for version {version} (its checksum differs). " +
                                              "Download it again from the link in the recipe – or, if a newer version is published, add that version to the recipe.");
                if (isTar)
                {
                    unpacked = Path.Combine(Path.GetTempPath(), "gamey-unpack-" + Guid.NewGuid().ToString("N")[..8]);
                    Directory.CreateDirectory(unpacked);
                    var x = await Proc.RunAsync("/usr/bin/tar", ["-xf", source, "-C", unpacked], ct: ct);
                    if (!x.Ok) throw new BottleException($"Couldn't unpack {Path.GetFileName(source)}: {x.Tail(3)}");
                    root = unpacked;
                }
                else root = await MountAsync(source, mounts, ct);
                foreach (var inner in ver.Open)
                {
                    var found = Expand(root, inner);
                    if (found.Count == 0)
                        throw new BottleException($"Expected a disk image called '{inner}' inside {Path.GetFileName(source)} but it isn't there. " +
                                                  $"What I can see: {string.Join(", ", Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).Order().Take(15))}");
                    root = await MountAsync(found[0], mounts, ct);
                }
            }

            var store = new RuntimeStore(_home);
            var finalDir = store.DirFor(runtimeName, version);
            var staging = finalDir + ".importing";
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);

            var copied = new List<string>();
            var missing = new List<string>();
            foreach (var rule in ver.Copy)
            {
                var matches = Expand(root, rule.From!);
                if (matches.Count == 0) { missing.Add(rule.From!); continue; }
                foreach (var m in matches)
                {
                    var dest = rule.To!.EndsWith('/') ? Path.Combine(staging, rule.To, Path.GetFileName(m)) : Path.Combine(staging, rule.To);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    await CopyAsync(m, dest, ct);
                    copied.Add(Path.GetRelativePath(staging, dest));
                }
            }
            if (missing.Count > 0)
            {
                Directory.Delete(staging, true);
                var top = Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).Order().Take(15);
                throw new BottleException($"These files weren't where {runtimeName}.yml says they are:\n  • {string.Join("\n  • ", missing)}\n" +
                                          $"What I can see at the top of the {(mounts.Count == 0 ? "folder" : "disk image")}: {string.Join(", ", top)}\n" +
                                          $"Fix the 'copy' list in recipes/runtimes/{runtimeName}.yml if Apple's layout differs.");
            }

            await Proc.RunAsync("/usr/bin/xattr", ["-dr", "com.apple.quarantine", staging], ct: ct);   // best effort
            await File.WriteAllTextAsync(Path.Combine(staging, "runtime.yml"),
                $"name: {runtimeName}\nversion: \"{version}\"\nimported: {DateTimeOffset.UtcNow:yyyy-MM-dd'T'HH:mm:ss'Z'}\nsource: {Path.GetFileName(source)}\nfiles:\n" +
                string.Concat(copied.Order().Select(f => $"  - {f}\n")) + RuntimeManifest.ToYaml(RuntimeManifest.Compute(staging)), ct);

            if (Directory.Exists(finalDir)) Directory.Delete(finalDir, true);
            Directory.Move(staging, finalDir);
            return new ImportResult(finalDir, copied.Order().ToList());
        }
        finally
        {
            if (unpacked is not null) try { Directory.Delete(unpacked, true); } catch { /* temp folder */ }
            for (var i = mounts.Count - 1; i >= 0; i--)   // the inner image first
            {
                await Proc.RunAsync("/usr/bin/hdiutil", ["detach", "-force", mounts[i]]);
                try { Directory.Delete(mounts[i]); } catch { /* still busy: harmless temp folder */ }
            }
        }
    }

    private static readonly string[] TarSuffixes = [".tar", ".tar.gz", ".tgz", ".tar.xz", ".tar.zst"];

    private static async Task<string> MountAsync(string image, List<string> mounts, CancellationToken ct)
    {
        var point = Path.Combine(Path.GetTempPath(), "gamey-mount-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(point);
        mounts.Add(point);
        var a = await Proc.RunAsync("/usr/bin/hdiutil", ["attach", "-nobrowse", "-readonly", "-noverify", "-mountpoint", point, image], ct: ct);
        if (!a.Ok) throw new BottleException($"Couldn't open the disk image {Path.GetFileName(image)}: {a.Tail(3)}");
        return point;
    }

    public static async Task<string> Sha256Async(string file, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(file);
        return Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
    }

    /// <summary>A path with an optional * in its last part.</summary>
    private static List<string> Expand(string root, string pattern)
    {
        var full = Path.Combine(root, pattern);
        var dir = Path.GetDirectoryName(full)!;
        var name = Path.GetFileName(full);
        if (!Directory.Exists(dir)) return [];
        if (!name.Contains('*')) return File.Exists(full) || Directory.Exists(full) ? [full] : [];
        return Directory.EnumerateFileSystemEntries(dir, name).Order().ToList();
    }

    /// <summary>Copies a file or folder, as a cheap APFS clone when possible.</summary>
    private static async Task CopyAsync(string from, string to, CancellationToken ct)
    {
        var r = await Proc.RunAsync("/bin/cp", ["-c", "-R", from, to], ct: ct);
        if (!r.Ok) r = await Proc.RunAsync("/bin/cp", ["-R", from, to], ct: ct);
        if (!r.Ok) throw new BottleException($"Couldn't copy {Path.GetFileName(from)}: {r.Tail(3)}");
    }
}
