using Gamey.Core.Bottles;
using Gamey.Core.Util;

namespace Gamey.Core.Recipes;

/// <summary>What an update brought: files under recipes/ that were added, changed or removed, in plain counts.</summary>
public sealed record RecipeUpdate(bool Cloned, IReadOnlyList<string> Added, IReadOnlyList<string> Changed, IReadOnlyList<string> Removed)
{
    public bool NothingNew => !Cloned && Added.Count == 0 && Changed.Count == 0 && Removed.Count == 0;

    public IReadOnlyList<string> NewGames => Added.Where(f => f.StartsWith("recipes/games/")).Select(f => Path.GetFileNameWithoutExtension(f)).ToList();

    public string Summary => Cloned ? "Got the recipes."
        : NothingNew ? "The recipes are up to date."
        : string.Join(", ", new[]
        {
            NewGames.Count > 0 ? $"new games: {string.Join(", ", NewGames)}" : null,
            Added.Count - NewGames.Count > 0 ? $"{Added.Count - NewGames.Count} new files" : null,
            Changed.Count > 0 ? $"{Changed.Count} changed" : null,
            Removed.Count > 0 ? $"{Removed.Count} removed" : null,
        }.OfType<string>()) + ".";
}

/// <summary>
/// Keeps Gamey's own copy of the recipes (a git clone in Application Support) up to date. Your own edits there are
/// kept: they are set aside during the update and put back on top (git stash, pull --rebase, stash pop). If an update
/// touches the same lines, nothing is changed and you're told which files. Folders of your own (GAMEY_RECIPES, a
/// developer checkout) are never touched.
/// </summary>
public sealed class RecipeUpdater
{
    /// <summary>The public recipe repository. Empty until it is published: set one under Settings (recipe_source).</summary>
    public const string DefaultSource = "";
    public const string DefaultBranch = "main";

    private readonly string _repo;
    private readonly Func<string?> _git;

    public RecipeUpdater(string? repoDir = null, Func<string?>? findGit = null)
    {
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

    private async Task<ProcResult> Git(CancellationToken ct, params string[] args) => await GitArgs(ct, args).ConfigureAwait(false);

    private async Task<ProcResult> GitArgs(CancellationToken ct, string[] args)
    {
        var git = _git() ?? throw new BottleException("Updating recipes needs git, which comes with Apple's Command Line Tools. Install them (the Library offers a button when an engine is built) and try again.");
        return await Proc.RunAsync(git, args, ct: ct).ConfigureAwait(false);
    }

    /// <summary>Files under recipes/ you changed in Gamey's copy (for a pull request later); empty without a clone.</summary>
    public async Task<IReadOnlyList<string>> LocalChangesAsync(CancellationToken ct = default)
    {
        if (!HasClone) return [];
        var r = await Git(ct, "-C", _repo, "status", "--porcelain", "--", "recipes").ConfigureAwait(false);
        return r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Length > 3 ? l[3..].Trim() : l).ToList();
    }

    /// <summary>Clones the recipes the first time, pulls them afterwards. Throws BottleException with a plain message.</summary>
    public async Task<RecipeUpdate> UpdateAsync(string? source, string? branch = null, Action<string>? status = null, CancellationToken ct = default)
    {
        source = string.IsNullOrWhiteSpace(source) ? DefaultSource : source.Trim();
        branch = string.IsNullOrWhiteSpace(branch) ? DefaultBranch : branch.Trim();
        if (string.IsNullOrEmpty(source))
            throw new BottleException("No recipe source is set yet. Enter the address of the Gamey recipe repository (a git URL) under Settings.");

        if (!HasClone)
        {
            status?.Invoke("Downloading the recipes…");
            Directory.CreateDirectory(Path.GetDirectoryName(_repo)!);
            if (Directory.Exists(_repo)) Directory.Delete(_repo, true);
            var clone = await Git(ct, "clone", "--filter=blob:none", "--branch", branch, source, _repo).ConfigureAwait(false);
            if (!clone.Ok)
            {
                if (Directory.Exists(_repo)) Directory.Delete(_repo, true);
                throw new BottleException($"The recipes couldn't be downloaded from {source}: {clone.Tail(2)}");
            }
            if (!Directory.Exists(RecipesDir)) throw new BottleException($"{source} has no recipes/ folder. Is it the Gamey repository?");
            return new RecipeUpdate(true, [], [], []);
        }

        status?.Invoke("Checking for new recipes…");
        await Git(ct, "-C", _repo, "remote", "set-url", "origin", source).ConfigureAwait(false);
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
