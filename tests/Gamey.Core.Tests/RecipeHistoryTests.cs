using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Gamey.Core.Tests.Bottles;
using Gamey.Core.Util;

namespace Gamey.Core.Tests;

/// <summary>Tested versions out of git, and bottles that stay on one.</summary>
public class RecipeHistoryTests(Xunit.Abstractions.ITestOutputHelper output) : BottleTestBase
{
    private const string Setup = "dmc5-steam";
    private readonly RecipeHistory _history = new();

    private string Git(params string[] args)
    {
        var r = Proc.Run("/usr/bin/git", ["-C", Recipes, "-c", "user.name=t", "-c", "user.email=t@localhost", "-c", "commit.gpgsign=false", .. args]);
        Assert.True(r.Ok, r.Tail(5));
        return r.Stdout.Trim();
    }

    private string Commit(string message) { Git("add", "-A"); Git("commit", "-q", "-m", message); return Git("rev-parse", "--short", "HEAD"); }

    private void Lock(string tested, string note)
    {
        var r = new RecipeResolver(Recipes) { IgnoreLock = true }.ResolveSetup(Setup)!;
        File.WriteAllText(RecipeLock.PathFor(Recipes, Setup), RecipeLock.Write(Setup, RecipeLock.Take(r), tested, note));
    }

    private string SetupFile => Path.Combine(Recipes, Setup + ".yml");

    /// <summary>Two tested versions (the second without retina scaling), then an untested change on top.</summary>
    private (string First, string Second) TwoVersions()
    {
        Git("init", "-q");
        Lock("2026-12-01", "first");
        var first = Commit("first test");
        File.AppendAllText(RecipeLock.PathFor(Recipes, Setup), "\n# only a comment\n");
        Commit("reformatted lock");
        File.WriteAllText(SetupFile, File.ReadAllText(SetupFile) + "\nenvironment:\n  GAMEY_TEST: \"2\"\n");
        Lock("2026-12-05", "second");
        var second = Commit("second test");
        return (first, second);
    }

    [Fact]
    public async Task Lists_each_test_once_newest_first()
    {
        var (first, second) = TwoVersions();
        var list = await _history.ListAsync(Recipes, Setup);
        Assert.Equal(["2026-12-05", "2026-12-01"], list.Select(v => v.Tested));
        Assert.Equal(second, list[0].Commit);
        Assert.Equal(2, list[1].Commits.Count);      // the reformatting commit is the same test
        Assert.Contains(first, list[1].Commits);
    }

    [Fact]
    public async Task A_version_that_needs_something_taken_down_is_refused_for_who_doesnt_have_it()
    {
        TwoVersions();
        var newest = (await _history.ListAsync(Recipes, Setup))[0];
        await _history.PrepareAsync(Home, Recipes, Setup, newest);          // works while the toolkit can be had
        RemoveRuntime("d3dmetal", "4.0-beta4");
        await _history.PrepareAsync(Home, Recipes, Setup, newest);          // not imported yet, but there is a link
        var file = Path.Combine(Recipes, "runtimes", "d3dmetal.yml");
        File.WriteAllLines(file, File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("url:")));
        var ex = await Assert.ThrowsAsync<BottleException>(() => _history.PrepareAsync(Home, Recipes, Setup, newest));
        Assert.Contains("can't be downloaded any more", ex.Message);
        ImportRuntime("d3dmetal", "4.0-beta4");
        await _history.PrepareAsync(Home, Recipes, Setup, newest);          // who has it keeps it
    }

    [Fact]
    public async Task Without_git_there_are_no_versions() => Assert.Empty(await _history.ListAsync(Recipes, Setup));

    [Fact]
    public async Task A_bottle_stays_on_its_version_until_another_is_picked()
    {
        TwoVersions();
        var list = await _history.ListAsync(Recipes, Setup);
        var old = await _history.PrepareAsync(Home, Recipes, Setup, list[1]);
        var service = Service();
        var b = await service.CreateAsync("Game", Setup, recipeCommit: old);
        Assert.Equal(old, b.Config.RecipeCommit);
        Assert.False(b.Config.Settings.Environment.ContainsKey("GAMEY_TEST"));

        Assert.False((await service.RefreshAsync(b.Slug)).Bottle.Config.Settings.Environment.ContainsKey("GAMEY_TEST"));   // the newest recipe has it, this bottle doesn't
        Assert.Empty(service.PendingChanges(b.Slug));

        var newest = await service.UseVersionAsync(b.Slug, null);
        Assert.Null(service.Get(b.Slug).Config.RecipeCommit);
        Assert.Equal("2", newest.Config.Settings.Environment["GAMEY_TEST"]);
        Assert.Equal(BottleStatus.Ready, newest.Status);
    }

    [Fact]
    public async Task Several_readers_can_ask_for_the_same_version_at_once()
    {
        var (first, _) = TwoVersions();
        var dirs = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => _history.EnsureSnapshotAsync(Home, Recipes, first))));
        Assert.True(File.Exists(Path.Combine(Assert.Single(dirs.Distinct()), Setup + ".yml")));
        Assert.Single(Directory.GetDirectories(Path.Combine(Home, "recipe-versions")));   // no half copies stay behind
    }

    [Fact]
    public async Task An_unknown_version_changes_nothing()
    {
        var service = Service();
        var b = await service.CreateAsync("Game", Setup);
        await Assert.ThrowsAsync<BottleException>(() => service.UseVersionAsync(b.Slug, "abcdef1"));
        await Assert.ThrowsAsync<BottleException>(() => service.UseVersionAsync(b.Slug, "../../x"));
        Assert.Null(service.Get(b.Slug).Config.RecipeCommit);
    }

    [Fact]
    public async Task Newer_recipes_are_found_without_touching_the_ones_in_use()
    {
        var source = Directory.CreateTempSubdirectory("gamey-src").FullName;
        var clone = Path.Combine(Home, "clone");
        try
        {
            void Src(params string[] a) => Assert.True(Proc.Run("/usr/bin/git", ["-C", source, "-c", "user.name=t", "-c", "user.email=t@localhost", "-c", "commit.gpgsign=false", .. a]).Ok);
            Src("init", "-q", "-b", "main");
            Directory.CreateDirectory(Path.Combine(source, "recipes"));
            File.WriteAllText(Path.Combine(source, "recipes", "a.yml"), "1");
            Src("add", "-A"); Src("commit", "-q", "-m", "1");
            var updater = new RecipeUpdater(clone);
            Assert.Equal("", (await updater.CheckAsync(source))!.From);   // nothing downloaded yet
            await updater.UpdateAsync(source);
            Assert.Null(await updater.CheckAsync(source));
            File.WriteAllText(Path.Combine(source, "recipes", "a.yml"), "2");
            Src("commit", "-q", "-am", "2");
            var news = await updater.CheckAsync(source);
            Assert.Equal(["recipes/a.yml"], news!.Files);
            Assert.Equal("1", File.ReadAllText(Path.Combine(clone, "recipes", "a.yml")));
            await updater.UpdateAsync(source);
            Assert.Null(await updater.CheckAsync(source));
            await Assert.ThrowsAsync<BottleException>(() => updater.CheckAsync(Path.Combine(source, "gone")));
        }
        finally { Directory.Delete(source, true); }
    }

    [Fact]
    public void Deleting_a_Steam_download_takes_only_that_game()
    {
        var apps = Path.Combine(SharedSteam.Dir(Home), "steamapps");
        foreach (var (id, dir) in new[] { ("10", "One"), ("20", "Two"), ("30", "..") })
        {
            if (dir != "..") { Directory.CreateDirectory(Path.Combine(apps, "common", dir)); File.WriteAllText(Path.Combine(apps, "common", dir, "game.exe"), "x"); }
            Directory.CreateDirectory(apps);
            File.WriteAllText(Path.Combine(apps, $"appmanifest_{id}.acf"), $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{dir}\"\n\t\"StateFlags\"\t\t\"4\"\n\t\"installdir\"\t\t\"{dir}\"\n}}\n");
        }
        Assert.True(SteamApps.DeleteDownload(Home, "10"));
        Assert.False(SteamApps.DeleteDownload(Home, "10"));
        Assert.False(Directory.Exists(Path.Combine(apps, "common", "One")));
        Assert.True(File.Exists(Path.Combine(apps, "common", "Two", "game.exe")));
        Assert.Throws<BottleException>(() => SteamApps.DeleteDownload(Home, "30"));   // a folder name that leads out of common/
        Assert.Throws<BottleException>(() => SteamApps.DeleteDownload(Home, "../20"));
        SharedSteam.Acquire(Home, "some-game");
        Assert.Throws<BottleException>(() => SteamApps.DeleteDownload(Home, "20"));   // Steam runs
    }

    [Fact]
    public void A_sign_in_shows_in_Steams_own_list_of_accounts()
    {
        Assert.False(SharedSteam.SignedIn(Home));
        var config = Path.Combine(SharedSteam.Dir(Home), "config");
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, "loginusers.vdf"), "\"users\"\n{\n}\n");
        Assert.False(SharedSteam.SignedIn(Home));
        File.WriteAllText(Path.Combine(config, "loginusers.vdf"), "\"users\"\n{\n\t\"76561190000000000\"\n\t{\n\t}\n}\n");
        Assert.True(SharedSteam.SignedIn(Home));
    }

    /// <summary>The repository's own history: each setup's versions are listed, and one either works exactly as tested or says why not.</summary>
    [Fact]
    public async Task The_repositorys_own_versions_are_listed_and_checked()
    {
        var root = TestPaths.RecipesRoot();
        if (await _history.HeadAsync(root) is null) return;   // a source download without git
        ImportRuntime("d3dmetal", "4.0-beta3");   // the first versions were tested with it, and Apple took it down
        var usable = 0;
        foreach (var setup in Directory.EnumerateFiles(Path.Combine(root, "locks"), "*.yml").Select(f => Path.GetFileNameWithoutExtension(f)!))
            foreach (var v in await _history.ListAsync(root, setup))
                try { await _history.PrepareAsync(Home, root, setup, v); usable++; output.WriteLine($"{setup} {v.Tested} {v.Commit}: ok"); }
                catch (BottleException ex) { Assert.Contains(v.Tested, ex.Message); output.WriteLine($"{setup} {v.Tested} {v.Commit}: {ex.Message}"); }
        Assert.True(usable > 0);
    }
}
