using System.Text.RegularExpressions;
using Gamey.Core.Bottles;
using Gamey.Core.Util;

namespace Gamey.Core.Recipes;

/// <summary>What an update brought: files under recipes/ that were added, changed or removed, in plain counts.</summary>
public sealed record RecipeUpdate(bool Cloned, IReadOnlyList<string> Added, IReadOnlyList<string> Changed, IReadOnlyList<string> Removed)
{
    /// <summary>Where a copy with edits of your own was put, when it couldn't be merged.</summary>
    public string? KeptAside { get; init; }

    public bool NothingNew => !Cloned && Added.Count == 0 && Changed.Count == 0 && Removed.Count == 0;

    public IReadOnlyList<string> NewGames => Added.Where(f => f.StartsWith("recipes/games/")).Select(f => Path.GetFileNameWithoutExtension(f)).ToList();

    public string Summary => What + (KeptAside is null ? "" : $" The old copy with your own edits is in {KeptAside}.");

    private string What => Cloned ? "Got the recipes."
        : NothingNew ? "The recipes are up to date."
        : string.Join(", ", new[]
        {
            NewGames.Count > 0 ? $"new games: {string.Join(", ", NewGames)}" : null,
            Added.Count - NewGames.Count > 0 ? $"{Added.Count - NewGames.Count} new files" : null,
            Changed.Count > 0 ? $"{Changed.Count} changed" : null,
            Removed.Count > 0 ? $"{Removed.Count} removed" : null,
        }.OfType<string>()) + ".";
}

/// <summary>Newer recipes are waiting: the commit in use (empty before the first download), the new one, and the files that differ.</summary>
public sealed record RecipeNews(string From, string To, IReadOnlyList<string> Files);

/// <summary>
/// Keeps Gamey's own copy of the recipes (a git clone in Application Support) up to date. Your own edits there are
/// kept: they are set aside during the update and put back on top (git stash, pull --rebase, stash pop). If an update
/// touches the same lines, nothing is changed and you're told which files. Folders of your own (GAMEY_RECIPES, a
/// developer checkout) are never touched.
/// </summary>
public sealed partial class RecipeUpdater
{
    /// <summary>The recipe repository. Another one can be set under Settings (recipe_source).</summary>
    public const string DefaultSource = "https://github.com/DarkNebula0/gamey";
    public const string DefaultBranch = "main";

    private readonly string _repo;
    private readonly Func<string?> _git;
    private readonly HttpClient _http;

    public RecipeUpdater(string? repoDir = null, Func<string?>? findGit = null, HttpMessageHandler? web = null)
    {
        _http = web is null ? SharedHttp : NewHttp(web);
        _repo = repoDir ?? RecipeLocation.ManagedRepo;
        _git = findGit ?? FindGit;
    }

    public string RepoDir => _repo;
    public string RecipesDir => Path.Combine(_repo, "recipes");
    public bool HasClone => Directory.Exists(Path.Combine(_repo, ".git"));

    /// <summary>
    /// A git that won't pop up a dialog: Homebrew's, or Apple's once the Command Line Tools are installed
    /// (without them, /usr/bin/git only offers to install them).
    /// </summary>
    public static string? FindGit()
    {
        foreach (var p in new[] { "/opt/homebrew/bin/git", "/usr/local/bin/git" })
            if (File.Exists(p)) return p;
        return Proc.Run("/usr/bin/xcode-select", ["-p"]).Ok ? "/usr/bin/git" : null;
    }

    /// <summary>What git says about a repository that is private, isn't there or can't be reached, in plain words.</summary>
    private static BottleException CouldNotGet(string source, ProcResult git) => new(
        git.Stderr.Contains("terminal prompts disabled") || git.Stderr.Contains("not found") ? $"There are no public recipes at {source}."
        : git.Stderr.Contains("resolve host") || git.Stderr.Contains("Failed to connect") ? "The recipes couldn't be downloaded. Check your internet connection and try again."
        : $"The recipes couldn't be downloaded from {source}: {git.Tail(2)}");

    /// <summary>Nobody would see git ask for a password.</summary>
    private static readonly Dictionary<string, string> NoQuestions = new() { ["GIT_TERMINAL_PROMPT"] = "0" };

    private async Task<ProcResult> Git(CancellationToken ct, params string[] args) => await GitArgs(ct, args).ConfigureAwait(false);

    private async Task<ProcResult> GitArgs(CancellationToken ct, string[] args)
    {
        var git = _git() ?? throw new BottleException("Updating recipes needs git, which comes with Apple's Command Line Tools. Install them (the Library offers a button when an engine is built) and try again.");
        return await Proc.RunAsync(git, args, env: NoQuestions, ct: ct).ConfigureAwait(false);
    }

    /// <summary>The address as git takes it. "me/gamey" and "github.com/me/gamey" are repositories on GitHub; nothing is Gamey's own.</summary>
    public static string Normalize(string? source)
    {
        var s = source?.Trim().TrimEnd('/') ?? "";
        if (s.Length == 0) return DefaultSource;
        if (s.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase)) s = "https://" + s;
        else if (ShortName().IsMatch(s) && !Directory.Exists(s)) s = "https://github.com/" + s;
        return GitHubAddress().Match(s) is { Success: true } m ? "https://github.com/" + m.Groups["repo"].Value : s;
    }

    [GeneratedRegex(@"^[\w-][\w.-]*/[\w-][\w.-]*$")]
    private static partial Regex ShortName();

    public static bool IsOwn(string? source) => Normalize(source).Equals(DefaultSource, StringComparison.OrdinalIgnoreCase);

    /// <summary>The copy on this Mac was made from this repository and branch. An older copy that doesn't say its branch counts as this one.</summary>
    private async Task<bool> IsFromAsync(string source, string branch, CancellationToken ct)
    {
        string from, of;
        if (!HasClone) (from, of) = Copy is { } c ? (c.Source, c.Branch) : (source, branch);
        else if (_git() is null) return false;
        else
        {
            async Task<string> Config(string key) => (await Git(ct, "-C", _repo, "config", "--get", key).ConfigureAwait(false)).Stdout.Trim();
            (from, of) = (await Config("gamey.source").ConfigureAwait(false), await Config("gamey.branch").ConfigureAwait(false));
            if (from.Length == 0) from = await Config("remote.origin.url").ConfigureAwait(false);
            if (of.Length == 0) of = branch;
        }
        return Normalize(from).Equals(Normalize(source), StringComparison.OrdinalIgnoreCase) && of == branch;
    }

    /// <summary>The copy has work of your own in it: changed files, commits that were never pushed, or edits set aside.</summary>
    private async Task<bool> EditedAsync(CancellationToken ct)
    {
        if (!HasRecipes) return false;
        if (!HasClone) return Copy?.Files != Fingerprint(Hashes(RecipesDir));
        if (_git() is null) return true;   // nobody can tell
        async Task<string> Out(params string[] a) => (await GitArgs(ct, ["-C", _repo, .. a]).ConfigureAwait(false)) is { Ok: true } r ? r.Stdout.Trim() : "?";
        return await Out("status", "--porcelain").ConfigureAwait(false) != "" || await Out("stash", "list").ConfigureAwait(false) != ""
            || await Out("rev-list", "--count", "HEAD", "--branches", "--not", "--remotes").ConfigureAwait(false) != "0";
    }

    /// <summary>Files under recipes/ you changed in Gamey's copy (for a pull request later); empty without a clone.</summary>
    public async Task<IReadOnlyList<string>> LocalChangesAsync(CancellationToken ct = default)
    {
        if (!HasClone) return [];
        var r = await Git(ct, "-C", _repo, "status", "--porcelain", "--", "recipes").ConfigureAwait(false);
        return r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Length > 3 ? l[3..].Trim() : l).ToList();
    }

    /// <summary>
    /// Looks whether the source has newer recipes, without changing anything in use. Null: up to date. Throws BottleException
    /// with a plain message when the source can't be reached.
    /// </summary>
    public async Task<RecipeNews?> CheckAsync(string? source, string? branch = null, CancellationToken ct = default)
    {
        source = Normalize(source);
        branch = string.IsNullOrWhiteSpace(branch) ? DefaultBranch : branch.Trim();
        if (!HasClone && _git() is null)
        {
            var now = await RemoteCommitAsync(source, branch, ct).ConfigureAwait(false);
            return now == Copy?.Commit ? null : new RecipeNews(CopyCommit ?? "", now[..7], []);
        }
        if (!HasClone || !await IsFromAsync(source, branch, ct).ConfigureAwait(false))
        {
            var remote = await Git(ct, "ls-remote", "--heads", "--", source, branch).ConfigureAwait(false);
            if (!remote.Ok) throw CouldNotGet(source, remote);
            if (remote.Stdout.Trim().Length < 7) throw new BottleException($"The recipes at {source} have no branch '{branch}'.");
            return Copy is { } copy && remote.Stdout.StartsWith(copy.Commit, StringComparison.Ordinal) && copy.Commit.Length == 40 ? null : new RecipeNews(CopyCommit ?? "", remote.Stdout.Trim()[..7], []);
        }
        var fetch = await Git(ct, "-C", _repo, "fetch", "--", source, branch).ConfigureAwait(false);
        if (!fetch.Ok) throw new BottleException($"The recipes at {source} couldn't be reached: {fetch.Tail(2)}");
        async Task<string> Out(params string[] a) => (await GitArgs(ct, ["-C", _repo, .. a]).ConfigureAwait(false)).Stdout.Trim();
        if (await Out("rev-list", "--count", "HEAD..FETCH_HEAD").ConfigureAwait(false) is "0" or "") return null;
        var files = (await Out("diff", "--name-only", "HEAD...FETCH_HEAD", "--", "recipes").ConfigureAwait(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return new RecipeNews(await Out("rev-parse", "--short", "HEAD").ConfigureAwait(false), await Out("rev-parse", "--short", "FETCH_HEAD").ConfigureAwait(false), files);
    }

    /// <summary>Clones the recipes the first time (or downloads them, without git), pulls them afterwards. Throws BottleException with a plain message.</summary>
    public async Task<RecipeUpdate> UpdateAsync(string? source, string? branch = null, Action<string>? status = null, CancellationToken ct = default)
    {
        source = Normalize(source);
        branch = string.IsNullOrWhiteSpace(branch) ? DefaultBranch : branch.Trim();
        var same = await IsFromAsync(source, branch, ct).ConfigureAwait(false);
        if (!HasClone || !same)
        {
            // Another repository or branch: a new copy takes the old one's place. Pulling would mix the two.
            status?.Invoke("Downloading the recipes…");
            if (_git() is null) return await DownloadAsync(source, branch, same, ct).ConfigureAwait(false);
            var fresh = TempRepo();
            try
            {
                var clone = await Git(ct, "clone", "--filter=blob:none", "--branch", branch, "--", source, fresh).ConfigureAwait(false);
                if (!clone.Ok) throw CouldNotGet(source, clone);
                if (!Directory.Exists(Path.Combine(fresh, "recipes"))) throw NoRecipesIn(source);
                await Git(ct, "-C", fresh, "config", "gamey.source", source).ConfigureAwait(false);
                await Git(ct, "-C", fresh, "config", "gamey.branch", branch).ConfigureAwait(false);
                return new RecipeUpdate(true, [], [], []) { KeptAside = TakePlace(fresh, await EditedAsync(ct).ConfigureAwait(false)) };
            }
            finally { if (Directory.Exists(fresh)) Directory.Delete(fresh, true); }
        }

        status?.Invoke("Checking for new recipes…");
        var before = (await Git(ct, "-C", _repo, "rev-parse", "HEAD").ConfigureAwait(false)).Stdout.Trim();
        string[] Who = ["-c", "user.name=Gamey", "-c", "user.email=gamey@localhost"];
        // Own edits: set aside, update, put back. If putting them back clashes, go back to exactly how it was.
        var edited = (await LocalChangesAsync(ct).ConfigureAwait(false)).Count > 0
            || (await Git(ct, "-C", _repo, "status", "--porcelain").ConfigureAwait(false)).Stdout.Trim().Length > 0;
        if (edited)
        {
            var stash = await Git(ct, ["-C", _repo, .. Who, "stash", "push", "--include-untracked", "-m", "gamey: own edits"]).ConfigureAwait(false);
            if (!stash.Ok) throw new BottleException($"Your own edits couldn't be set aside for the update: {stash.Tail(2)}");
        }
        var pull = await Git(ct, ["-C", _repo, .. Who, "pull", "--rebase", "origin", branch]).ConfigureAwait(false);
        if (!pull.Ok)
        {
            await Git(ct, "-C", _repo, "rebase", "--abort").ConfigureAwait(false);
            await Git(ct, "-C", _repo, "reset", "--hard", before).ConfigureAwait(false);
            if (edited) await Git(ct, "-C", _repo, "stash", "pop").ConfigureAwait(false);
            throw new BottleException($"The recipes couldn't be updated: {pull.Tail(2)}");
        }
        if (edited)
        {
            var pop = await Git(ct, "-C", _repo, "stash", "pop").ConfigureAwait(false);
            if (!pop.Ok)
            {
                var conflicts = (await Git(ct, "-C", _repo, "diff", "--name-only", "--diff-filter=U").ConfigureAwait(false)).Stdout
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries);
                await Git(ct, "-C", _repo, "reset", "--hard", before).ConfigureAwait(false);
                await Git(ct, "-C", _repo, "stash", "pop").ConfigureAwait(false);   // onto the old version: always fits
                throw new BottleException($"The update changes the same lines as your own edits in: {(conflicts.Length > 0 ? string.Join(", ", conflicts) : "some files")}. Nothing was changed. Keep your version, or undo your edits there and update again.");
            }
        }
        var after = (await Git(ct, "-C", _repo, "rev-parse", "HEAD").ConfigureAwait(false)).Stdout.Trim();
        if (before == after) return new RecipeUpdate(false, [], [], []);

        var diff = (await Git(ct, "-C", _repo, "diff", "--name-status", before, after, "--", "recipes").ConfigureAwait(false)).Stdout
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Where(p => p.Length >= 2).ToList();
        List<string> Of(char c) => diff.Where(p => p[0][0] == c).Select(p => p[^1]).ToList();
        return new RecipeUpdate(false, Of('A'), Of('M').Concat(Of('R')).ToList(), Of('D'));
    }
}
