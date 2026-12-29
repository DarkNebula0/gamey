using System.Text.RegularExpressions;
using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Util;

namespace Gamey.Core.Recipes;

/// <summary>
/// One tested state of a setup, read from the history of its lock file. <see cref="Commits"/> are the commits that hold
/// this same test, newest first (a commit that only reformats the lock doesn't make a new version).
/// </summary>
public sealed record TestedVersion(IReadOnlyList<string> Commits, string Tested, string? Note, LockSnapshot Snapshot)
{
    public string Commit => Commits[0];
}

/// <summary>
/// The older, tested versions of a setup. The recipes live in git, so every commit that wrote recipes/locks/&lt;setup&gt;.yml
/// is a state somebody played. A bottle can stay on one: its whole recipes folder is copied out of that commit to
/// &lt;home&gt;/recipe-versions/&lt;commit&gt;, so later recipe updates can't change the bottle.
/// </summary>
public sealed partial class RecipeHistory(Func<string?>? findGit = null)
{
    private readonly Func<string?> _git = findGit ?? RecipeUpdater.FindGit;

    [GeneratedRegex("^[0-9a-f]{7,40}$")]
    private static partial Regex CommitPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]*$")]
    private static partial Regex SetupPattern();

    /// <summary>Where the recipes of one commit are kept.</summary>
    public static string SnapshotDir(string home, string commit)
    {
        if (!CommitPattern().IsMatch(commit)) throw new BottleException($"'{commit}' is not a recipe version.");
        return Path.Combine(home, "recipe-versions", commit);
    }

    private async Task<ProcResult?> Git(string root, CancellationToken ct, params string[] args) =>
        _git() is { } git && Directory.Exists(root) ? await Proc.RunAsync(git, ["-C", root, .. args], ct: ct).ConfigureAwait(false) : null;

    /// <summary>The commit the recipes are at, and whether there are edits on top. Null when the folder isn't in git.</summary>
    public async Task<(string Commit, bool Edited)?> HeadAsync(string root, CancellationToken ct = default)
    {
        if (await Git(root, ct, "rev-parse", "--short", "HEAD").ConfigureAwait(false) is not { Ok: true } head) return null;
        var status = await Git(root, ct, "status", "--porcelain", "--", ".").ConfigureAwait(false);
        return (head.Stdout.Trim(), status is { Ok: true } && status.Stdout.Trim().Length > 0);
    }

    /// <summary>The tested versions of a setup, newest first. Empty without git (a copy downloaded before there was a git has no history).</summary>
    public async Task<IReadOnlyList<TestedVersion>> ListAsync(string root, string setup, CancellationToken ct = default)
    {
        if (!SetupPattern().IsMatch(setup)) return [];
        var file = $"./{RecipeLock.Folder}/{setup}.yml";
        if (await Git(root, ct, "log", "--format=%h", "--", file).ConfigureAwait(false) is not { Ok: true } log) return [];
        var list = new List<TestedVersion>();
        foreach (var commit in log.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (await Git(root, ct, "show", $"{commit}:{file}").ConfigureAwait(false) is not { Ok: true } text) continue;   // deleted there, or not downloaded and offline
            if (RecipeLock.Read(text.Stdout, out _) is not { } read || read.Tested is "" or RecipeVersions.BumpedTested) continue;   // an older format, or never played
            if (list.Count > 0 && list[^1] is var last && last.Tested == read.Tested && last.Note == read.Note && RecipeLock.Compare(last.Snapshot, read.Snapshot).Count == 0)
                list[^1] = last with { Commits = [.. last.Commits, commit] };
            else list.Add(new TestedVersion([commit], read.Tested, read.Note, read.Snapshot));
        }
        return list;
    }

    /// <summary>Copies the recipes of a commit into the storage folder (once) and returns that folder.</summary>
    public async Task<string> EnsureSnapshotAsync(string home, string root, string commit, CancellationToken ct = default)
    {
        var dir = SnapshotDir(home, commit);
        if (Directory.Exists(dir)) return dir;
        var temp = $"{dir}.{Guid.NewGuid():N}.tmp";
        Directory.CreateDirectory(temp);
        try
        {
            var tar = Path.Combine(temp, ".recipes.tar");
            var made = await Git(root, ct, "archive", "--format=tar", "-o", tar, commit, ".").ConfigureAwait(false)
                ?? throw new BottleException("Older versions need git, which comes with Apple's Command Line Tools.");
            if (!made.Ok) throw new BottleException($"The recipes of version {commit} couldn't be read: {made.Tail(2)}");
            var unpacked = await Proc.RunAsync("/usr/bin/tar", ["-xf", tar, "-C", temp], ct: ct).ConfigureAwait(false);
            if (!unpacked.Ok) throw new BottleException($"The recipes of version {commit} couldn't be unpacked: {unpacked.Tail(2)}");
            File.Delete(tar);
            try { Directory.Move(temp, dir); }
            catch (IOException) when (Directory.Exists(dir)) { /* someone else made the same copy meanwhile */ }
            return dir;
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }

    /// <summary>
    /// Gets a tested version ready to use and returns the commit to stay on: the newest of its commits whose recipes still
    /// work in this Gamey and give exactly what was tested. Throws when none does, so nobody ends up on an untested mix.
    /// </summary>
    public async Task<string> PrepareAsync(string home, string root, string setup, TestedVersion version, CancellationToken ct = default)
    {
        string? why = null;
        foreach (var commit in version.Commits)
        {
            var dir = await EnsureSnapshotAsync(home, root, commit, ct).ConfigureAwait(false);
            var r = new RecipeResolver(dir).ResolveSetup(setup);
            if (r is null) { why ??= "its recipe isn't there"; continue; }
            if (r.HasErrors) { why ??= r.Diagnostics.First(d => d.Severity == Severity.Error).Message; continue; }
            if (new RuntimeFetcher(home, root).Gone(r.Runtimes) is [var gone, ..]) { why ??= $"it needs {gone.Name} {gone.Version}, which can't be downloaded any more"; continue; }
            var differs = RecipeLock.Compare(version.Snapshot, RecipeLock.Take(r));
            if (differs.Count == 0) return commit;
            why ??= "this Gamey would set it up differently: " + string.Join("; ", differs.Take(3).Select(d => d.Change));
        }
        throw new BottleException($"The version tested {version.Tested} can't be used with this Gamey ({why}).");
    }
}
