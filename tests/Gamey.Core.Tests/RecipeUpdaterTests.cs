using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Gamey.Core.Util;
using Xunit;

namespace Gamey.Core.Tests.Recipes;

/// <summary>Gamey's own copy of the recipes: cloned once, updated with git, your own edits kept.</summary>
public sealed class RecipeUpdaterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-updater-").FullName;
    private string Upstream => Path.Combine(_dir, "upstream");
    private string Clone => Path.Combine(_dir, "data", "recipes-repo");
    private static readonly string? GitPath = RecipeUpdater.FindGit();

    public void Dispose() => Directory.Delete(_dir, true);

    private void Run(string cwd, params string[] args)
    {
        var r = Proc.Run(GitPath!, ["-C", cwd, "-c", "user.name=t", "-c", "user.email=t@t", .. args]);
        Assert.True(r.Ok, r.Stderr);
    }

    private void Commit(string file, string text, string message = "change")
    {
        var path = Path.Combine(Upstream, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        Run(Upstream, "add", "-A");
        Run(Upstream, "commit", "-q", "-m", message);
    }

    private void InitUpstream()
    {
        Directory.CreateDirectory(Upstream);
        Run(Upstream, "init", "-q", "-b", "main");
        Commit("recipes/games/overwatch.yml", "name: Overwatch 2\nkind: game\n", "first");
    }

    [Fact]
    public async Task Clones_once_then_reports_what_an_update_brought()
    {
        if (GitPath is null) return;
        InitUpstream();
        var u = new RecipeUpdater(Clone);

        var first = await u.UpdateAsync(Upstream);
        Assert.True(first.Cloned);
        Assert.True(File.Exists(Path.Combine(u.RecipesDir, "games", "overwatch.yml")));
        Assert.True((await u.UpdateAsync(Upstream)).NothingNew);

        Commit("recipes/games/diablo.yml", "name: Diablo IV\nkind: game\n");
        Commit("recipes/games/overwatch.yml", "name: Overwatch 2\nkind: game\ndescription: new\n");
        var second = await u.UpdateAsync(Upstream);

        Assert.Equal(["diablo"], second.NewGames);
        Assert.Equal(["recipes/games/overwatch.yml"], second.Changed);
        Assert.Contains("new games: diablo", second.Summary);
    }

    [Fact]
    public async Task Own_edits_are_kept_and_a_conflict_changes_nothing()
    {
        if (GitPath is null) return;
        InitUpstream();
        Commit("recipes/features/x.yml", "a: 1\nb: 2\n");
        var u = new RecipeUpdater(Clone);
        await u.UpdateAsync(Upstream);

        // An edit of my own, and an unrelated upstream change: both survive.
        File.WriteAllText(Path.Combine(u.RecipesDir, "features", "x.yml"), "a: 1\nb: mine\n");
        Commit("recipes/games/diablo.yml", "name: Diablo IV\nkind: game\n");
        await u.UpdateAsync(Upstream);
        Assert.Equal("a: 1\nb: mine\n", File.ReadAllText(Path.Combine(u.RecipesDir, "features", "x.yml")));
        Assert.True(File.Exists(Path.Combine(u.RecipesDir, "games", "diablo.yml")));
        Assert.Equal(["recipes/features/x.yml"], await u.LocalChangesAsync());

        // Upstream changes the same line: refused, my edit stays as it was.
        Commit("recipes/features/x.yml", "a: 1\nb: theirs\n");
        var ex = await Assert.ThrowsAsync<BottleException>(() => u.UpdateAsync(Upstream));
        Assert.Contains("x.yml", ex.Message);
        Assert.Equal("a: 1\nb: mine\n", File.ReadAllText(Path.Combine(u.RecipesDir, "features", "x.yml")));
    }

    [Fact]
    public async Task Without_a_source_it_says_where_to_set_one() =>
        Assert.Contains("Settings", (await Assert.ThrowsAsync<BottleException>(() => new RecipeUpdater(Clone).UpdateAsync(null))).Message);

    [Fact]
    public void The_location_prefers_your_own_folders_and_then_gameys_clone()
    {
        var data = Path.Combine(_dir, "data");
        var app = Path.Combine(_dir, "Gamey.app", "Contents");
        Directory.CreateDirectory(Path.Combine(app, "MacOS"));
        Directory.CreateDirectory(Path.Combine(app, "Resources", "recipes"));
        var exe = Path.Combine(app, "MacOS") + "/";

        Assert.Equal(RecipeOrigin.Environment, RecipeLocation.Find(exe, "/mine", data).Origin);
        Assert.Equal(RecipeOrigin.Bundled, RecipeLocation.Find(exe, "", data).Origin);
        Directory.CreateDirectory(Path.Combine(data, "recipes-repo", "recipes"));
        var managed = RecipeLocation.Find(exe, "", data);
        Assert.Equal(RecipeOrigin.Managed, managed.Origin);
        Assert.True(managed.Updatable);
        Assert.Equal(RecipeOrigin.Checkout, RecipeLocation.Find(AppContext.BaseDirectory, "", data).Origin);   // this repository
    }
}
