using Gamey.App.Services;
using Gamey.Core.Bottles;
using Gamey.Core.Recipes;

namespace Gamey.App.ViewModels;

/// <summary>A version a setup can be on: a tested one (with its commit), or the newest recipe.</summary>
/// <param name="Usable">The commit to stay on; null for the newest, or when <paramref name="Blocked"/> says why it can't be used.</param>
public sealed record SetupVersion(string Id, TestedVersion? Test, LockSnapshot Snapshot, string Commit, string? Usable, string? Blocked)
{
    public const string NewestId = "newest";
    public bool IsNewest => Id == NewestId;
    public string Name => IsNewest ? "the newest" : Format.Day(Test!.Tested);
    public string Title => IsNewest ? "Newest" : $"Tested {Format.Day(Test!.Tested)}";
}

/// <summary>The versions of one setup, and what its bottle would get from the newest recipe.</summary>
public sealed record VersionList(string Recipe, IReadOnlyList<SetupVersion> Versions, IReadOnlyList<string> Pending)
{
    public SetupVersion Newest => Versions[0];
    public bool HasTested => Versions.Count > 1;

    /// <summary>The version a bottle is on; without a bottle, the one an install would take.</summary>
    public SetupVersion Used(Bottle? bottle) =>
        bottle is null ? Versions.FirstOrDefault(v => v.Usable is not null) ?? Newest
        : bottle.Config.RecipeCommit is { } c ? Versions.FirstOrDefault(v => v.Test?.Commits.Contains(c) == true) ?? Unlisted(c)
        : Newest;

    /// <summary>The bottle stays on a commit that is in no list (another recipe source since then).</summary>
    private SetupVersion Unlisted(string commit) => new(commit, new TestedVersion([commit], commit, null, Newest.Snapshot), Newest.Snapshot, commit, commit, null);

    /// <summary>Reads them from the recipes' history and tries each, so a version that can't be used says so before it is picked.</summary>
    public static async Task<VersionList> ReadAsync(Workspace ws, SetupState setup, CancellationToken ct)
    {
        var (root, home, service) = (ws.RecipesRoot, ws.Home, ws.Service);
        var history = new RecipeHistory();
        var now = new RecipeResolver(root).ResolveSetup(setup.Recipe) ?? throw new BottleException($"There is no recipe called '{setup.Recipe}'.");
        var head = await history.HeadAsync(root, ct).ConfigureAwait(false);
        var list = new List<SetupVersion> { new(SetupVersion.NewestId, null, RecipeLock.Take(now), head is { } h ? h.Commit + (h.Edited ? " + edits" : "") : "", null, null) };
        foreach (var t in await history.ListAsync(root, setup.Recipe, ct).ConfigureAwait(false))
        {
            string? usable = null, blocked = null;
            try { usable = await history.PrepareAsync(home, root, setup.Recipe, t, ct).ConfigureAwait(false); }
            catch (BottleException ex) { blocked = ex.Message; }
            list.Add(new SetupVersion(t.Commit, t, t.Snapshot, usable ?? t.Commit, usable, blocked));
        }
        IReadOnlyList<string> pending = [];
        if (setup.Bottle is { } b) try { pending = service.PendingChanges(b.Slug); } catch (BottleException) { /* shown when something is done with it */ }
        return new VersionList(setup.Recipe, list, pending);
    }

    /// <summary>What differs between two versions, grouped by kind, old to new.</summary>
    public static IReadOnlyList<DiffRow> Diff(LockSnapshot from, LockSnapshot to)
    {
        var rows = new List<DiffRow>();
        foreach (var kind in RecipeLock.Compare(from, to).GroupBy(d => d.Key.Split('.')[0]))
        {
            var (title, word) = kind.Key switch { "engine" => ("Engine", "engine "), "runtimes" => ("Runtime", "runtime "), "features" => ("Feature", "feature "), _ => ("Patch", "patch ") };
            var changes = kind.Select(d => d.Change).ToList();
            void Group(string label, Func<string, string?> name)
            {
                var names = changes.Select(name).OfType<string>().ToList();
                if (names.Count > 0) rows.Add(new DiffRow(title, label + string.Join(", ", names)));
            }
            string? New(string c) => c.StartsWith("new " + word) ? c[(4 + word.Length)..] : null;
            string? Gone(string c) => c.EndsWith(" is no longer used") ? c[word.Length..^" is no longer used".Length] : null;
            Group("new: ", New);
            Group("removed: ", Gone);
            rows.AddRange(changes.Where(c => New(c) is null && Gone(c) is null).Select(c => new DiffRow(title, c[word.Length..])));
        }
        return rows;
    }
}

public sealed record DiffRow(string Kind, string Text);
