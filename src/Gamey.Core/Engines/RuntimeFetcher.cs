using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Gamey.Core.Util;

namespace Gamey.Core.Engines;

public sealed record FetchOutcome(bool AlreadyImported, string? Source, ImportResult? Import);

/// <summary>
/// Gets a bring-your-own runtime into Gamey. For downloads that need a signed-in account (type "login", e.g. Apple's
/// D3DMetal) Gamey never touches credentials: it opens the recipe's link in the person's browser, waits for the file to
/// show up in the Downloads folder, checks it against the recipe's checksum and imports it.
/// </summary>
public sealed class RuntimeFetcher
{
    private readonly string _home;
    private readonly string _recipesRoot;
    private readonly Func<string, Task> _open;
    private readonly IReadOnlyList<string> _searchDirs;
    private readonly TimeSpan _poll;
    private readonly TimeSpan _timeout;

    public RuntimeFetcher(string home, string recipesRoot, Func<string, Task>? openUrl = null, IEnumerable<string>? searchDirs = null,
        TimeSpan? poll = null, TimeSpan? timeout = null)
    {
        _home = home;
        _recipesRoot = recipesRoot;
        _open = openUrl ?? (async url => await Proc.RunAsync("/usr/bin/open", [url]));
        _searchDirs = (searchDirs ?? DefaultSearchDirs(home)).ToList();
        _poll = poll ?? TimeSpan.FromSeconds(2);
        _timeout = timeout ?? TimeSpan.FromMinutes(30);
    }

    public static IEnumerable<string> DefaultSearchDirs(string home)
    {
        yield return SetupDownloads.DownloadsDir(home);
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private static readonly string[] PartialSuffixes = [".crdownload", ".download", ".part", ".partial", ".opdownload"];

    /// <summary>The finished file in one of the search folders, or null. A file still being written (a partial-download companion, size zero) doesn't count.</summary>
    public string? FindDownload(string fileName)
    {
        foreach (var dir in _searchDirs)
        {
            if (!Directory.Exists(dir)) continue;
            var path = Path.Combine(dir, fileName);
            if (!File.Exists(path) || new FileInfo(path).Length == 0) continue;
            if (PartialSuffixes.Any(s => File.Exists(path + s) || File.Exists(Path.Combine(dir, Path.GetFileNameWithoutExtension(fileName) + s)))) continue;
            return path;
        }
        return null;
    }

    /// <summary>Runtimes this resolved recipe uses that need importing and aren't imported yet.</summary>
    public IReadOnlyList<RuntimeUse> Missing(IEnumerable<RuntimeUse> used)
    {
        var store = new RuntimeStore(_home);
        var missing = new List<RuntimeUse>();
        foreach (var r in used)
        {
            var file = Path.Combine(_recipesRoot, "runtimes", r.Name + ".yml");
            if (!File.Exists(file)) continue;
            RuntimeDefinition def;
            try { def = RuntimeDefinition.Load(file); } catch (Exception) { continue; }
            if (def.Versions.TryGetValue(r.Version, out var ver) && ver.Copy.Count > 0 && !store.IsImported(r.Name, r.Version)) missing.Add(r);
        }
        return missing;
    }

    /// <summary>The name the runtime's download has, or null when its recipe doesn't say.</summary>
    public string? FileName(RuntimeUse? used)
    {
        var file = used is null ? "" : Path.Combine(_recipesRoot, "runtimes", used.Name + ".yml");
        return File.Exists(file) && RuntimeDefinition.Load(file).Versions.TryGetValue(used!.Version, out var v) ? v.Download?.File : null;
    }

    /// <summary>
    /// The missing ones nobody can get any more: their maker took them down, so the current recipes list them without a link
    /// (type "login" without url). Who imported one before keeps using it.
    /// </summary>
    public IReadOnlyList<RuntimeUse> Gone(IEnumerable<RuntimeUse> used) =>
        Missing(used).Where(r => RuntimeDefinition.Load(Path.Combine(_recipesRoot, "runtimes", r.Name + ".yml")).Versions[r.Version].Download is { Type: "login", Url: null or "" }).ToList();

    public async Task<FetchOutcome> GetAsync(string runtimeName, string version, Action<string>? status = null, CancellationToken ct = default)
    {
        var file = Path.Combine(_recipesRoot, "runtimes", runtimeName + ".yml");
        if (!File.Exists(file)) throw new BottleException($"There is no runtime called '{runtimeName}'.");
        var def = RuntimeDefinition.Load(file);
        if (!def.Versions.TryGetValue(version, out var ver))
            throw new BottleException($"{runtimeName} has no version '{version}'. Available versions: {string.Join(", ", def.Versions.Keys)}");
        if (new RuntimeStore(_home).IsImported(runtimeName, version)) return new FetchOutcome(true, null, null);

        var download = ver.Download;
        // Freely redistributable runtimes (DXVK): Gamey downloads the pinned file itself.
        if (download is { Type: "direct", Url: { Length: > 0 } directUrl })
        {
            if (download.Sha256 is not { Length: 64 } pinned)
                throw new BottleException($"{runtimeName} {version} has no sha256, so Gamey won't download it. Add it to recipes/runtimes/{runtimeName}.yml.");
            var name = download.File is { Length: > 0 } f ? f : Path.GetFileName(new Uri(directUrl).AbsolutePath);
            var dest = Path.Combine(SetupDownloads.DownloadsDir(_home), name);
            status?.Invoke($"Downloading {name}…");
            await Downloader.DownloadAsync(directUrl, dest, pinned, null, ct).ConfigureAwait(false);
            var imported = await new RuntimeImporter(_home, _recipesRoot).ImportAsync(runtimeName, version, dest, ct).ConfigureAwait(false);
            return new FetchOutcome(false, dest, imported);
        }
        if (download?.File is not { Length: > 0 } fileName)
            throw new BottleException($"{runtimeName} {version} can't be fetched automatically. Download it yourself and run:  gamey runtime import {runtimeName} <file.dmg> --version {version}\n" +
                                      string.Join("\n", (download?.Steps ?? []).Select(s => "  • " + s)));

        var found = FindDownload(fileName);
        if (found is null)
        {
            if (string.IsNullOrWhiteSpace(download.Url)) throw new BottleException($"{string.Join(" ", download.Steps)} The file is called {fileName}.".TrimStart());
            status?.Invoke($"Opening the download link in your browser. {string.Join(" ", download.Steps.Take(1))}");
            await _open(download.Url).ConfigureAwait(false);
            found = await WaitForAsync(fileName, status, ct).ConfigureAwait(false);
        }

        status?.Invoke($"Importing {Path.GetFileName(found)}…");
        var result = await new RuntimeImporter(_home, _recipesRoot).ImportAsync(runtimeName, version, found, ct).ConfigureAwait(false);
        return new FetchOutcome(false, found, result);
    }

    private async Task<string> WaitForAsync(string fileName, Action<string>? status, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        long lastSize = -1;
        string? last = null;
        while (DateTime.UtcNow - started < _timeout)
        {
            ct.ThrowIfCancellationRequested();
            var path = FindDownload(fileName);
            if (path is not null)
            {
                var size = new FileInfo(path).Length;
                if (size == lastSize && path == last) return path;   // same size twice in a row: the browser is done
                lastSize = size; last = path;
            }
            else status?.Invoke($"Waiting for {fileName} to appear in your Downloads folder…");
            await Task.Delay(_poll, ct).ConfigureAwait(false);
        }
        throw new BottleException($"{fileName} didn't show up in your Downloads folder within {(int)_timeout.TotalMinutes} minutes. " +
                                  $"Download it from the link and try again, or import it yourself:  gamey runtime import <runtime> <file.dmg>");
    }
}
