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

    /// <summary>GitHub's archive of a branch, as far as Gamey looks at it.</summary>
    internal sealed class FakeGitHub : HttpMessageHandler
    {
        public Dictionary<string, string> Files { get; } = new() { ["recipes/games/overwatch.yml"] = "name: Overwatch 2\nkind: game\n", ["README.md"] = "not a recipe" };
        public char Commit { get; set; } = 'a';
        public System.Net.HttpStatusCode Status { get; set; } = System.Net.HttpStatusCode.OK;
        public List<string> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.ToString());
            if (Status == 0) throw new HttpRequestException("offline");
            var sha = new string(Commit, 40);
            if (request.RequestUri.Host == "github.com") return new(Status) { Content = new StringContent($"001e# service=git-upload-pack\n0000015b{sha} HEAD\0multi_ack\n003f{sha} refs/heads/main\n0044{new string('9', 40)} refs/heads/main-2\n0000") };
            var bytes = new MemoryStream();
            await using (var zip = new System.IO.Compression.GZipStream(bytes, System.IO.Compression.CompressionMode.Compress, leaveOpen: true))
            await using (var tar = new System.Formats.Tar.TarWriter(zip))
            {
                await tar.WriteEntryAsync(new System.Formats.Tar.PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string> { ["comment"] = sha }), ct);
                foreach (var (name, text) in Files) await tar.WriteEntryAsync(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "gamey-main/" + name) { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)) }, ct);
                await tar.WriteEntryAsync(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.SymbolicLink, "gamey-main/recipes/link.yml") { LinkName = "/etc/passwd" }, ct);
            }
            return new(Status) { Content = new ByteArrayContent(bytes.ToArray()) };
        }
    }

    [Fact]
    public async Task Without_git_the_recipes_come_as_an_archive_and_stay_up_to_date()
    {
        var web = new FakeGitHub();
        web.Files["recipes/../../outside.yml"] = "no";
        var u = new RecipeUpdater(Clone, () => null, web);
        Assert.Equal("aaaaaaa", (await u.CheckAsync(null))!.To);
        Assert.True((await u.UpdateAsync(null)).Cloned);
        Assert.Contains("https://codeload.github.com/DarkNebula0/gamey/tar.gz/refs/heads/main", web.Asked);
        Assert.Equal(["games/overwatch.yml"], Directory.EnumerateFiles(u.RecipesDir, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(u.RecipesDir, p)));   // no links, nothing from outside
        Assert.False(File.Exists(Path.Combine(_dir, "outside.yml")) || File.Exists(Path.Combine(_dir, "data", "outside.yml")));
        Assert.Equal(("aaaaaaa", false), (u.CopyCommit, u.WantsClone));
        Assert.Null(await u.CheckAsync(null));

        web.Commit = 'b';
        web.Files["recipes/games/diablo.yml"] = "name: Diablo IV\nkind: game\n";
        web.Files["recipes/games/overwatch.yml"] = "name: Overwatch\nkind: game\n";
        Assert.Equal(("aaaaaaa", "bbbbbbb"), await u.CheckAsync(null) is { } n ? (n.From, n.To) : default);
        var second = await u.UpdateAsync(null);
        Assert.Equal(["diablo"], second.NewGames);
        Assert.Equal(["recipes/games/overwatch.yml"], second.Changed);
        Assert.Null(second.KeptAside);

        // Own edits can't be merged without git: they are kept next to the new copy.
        File.WriteAllText(Path.Combine(u.RecipesDir, "games", "diablo.yml"), "mine");
        var third = await u.UpdateAsync(null);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(third.KeptAside!, "recipes", "games", "diablo.yml")));
        Assert.Contains(third.KeptAside!, third.Summary);
        Assert.Equal(2, Directory.GetDirectories(Path.GetDirectoryName(Clone)!).Length);   // nothing half-done is left behind
    }

    [Fact]
    public async Task A_failed_download_changes_nothing_and_says_why()
    {
        var web = new FakeGitHub();
        var u = new RecipeUpdater(Clone, () => null, web);
        await u.UpdateAsync(null);
        foreach (var (status, says) in new[] { ((System.Net.HttpStatusCode)0, "internet"), (System.Net.HttpStatusCode.NotFound, "no public recipes"), (System.Net.HttpStatusCode.BadGateway, "502") })
        {
            web.Status = status;
            Assert.Contains(says, (await Assert.ThrowsAsync<BottleException>(() => u.UpdateAsync(null))).Message);
        }
        web.Status = System.Net.HttpStatusCode.OK;
        web.Files.Clear();
        Assert.Contains("no recipes/ folder", (await Assert.ThrowsAsync<BottleException>(() => u.UpdateAsync(null))).Message);
        Assert.True(File.Exists(Path.Combine(u.RecipesDir, "games", "overwatch.yml")));
        Assert.Contains("need git", (await Assert.ThrowsAsync<BottleException>(() => u.UpdateAsync("https://example.org/r.git"))).Message);
    }

    [Fact]
    public async Task The_plain_copy_becomes_a_clone_once_there_is_a_git()
    {
        if (GitPath is null) return;
        InitUpstream();
        await new RecipeUpdater(Clone, () => null, new FakeGitHub()).UpdateAsync(null);
        var u = new RecipeUpdater(Clone);
        Assert.True(u.WantsClone);
        await u.UpdateAsync(Upstream);
        Assert.Equal((true, false), (u.HasClone, u.WantsClone));
        Assert.Null(u.CopyCommit);
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(Clone)!));
        await Assert.ThrowsAsync<BottleException>(() => new RecipeUpdater(Path.Combine(_dir, "new", "r")).UpdateAsync(Path.Combine(_dir, "nothing")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_dir, "new")));
    }

    [Fact]
    public async Task Another_repository_replaces_the_copy_and_nothing_of_yours_is_lost()
    {
        if (GitPath is null) return;
        InitUpstream();
        var fork = Path.Combine(_dir, "fork");
        Run(_dir, "clone", "-q", Upstream, fork);
        File.WriteAllText(Path.Combine(fork, "recipes", "games", "mine.yml"), "name: Mine\nkind: game\n");
        Run(fork, "add", "-A"); Run(fork, "commit", "-q", "-m", "mine"); Run(fork, "branch", "dev");
        Commit("recipes/games/diablo.yml", "name: Diablo IV\nkind: game\n");
        var u = new RecipeUpdater(Clone);
        string[] Games() => Directory.GetFiles(Path.Combine(u.RecipesDir, "games")).Select(f => Path.GetFileNameWithoutExtension(f)).Order().ToArray();
        int Copies() => Directory.GetDirectories(Path.GetDirectoryName(Clone)!).Length;

        await u.UpdateAsync(Upstream);
        Assert.NotNull(await u.CheckAsync(fork));
        var switched = await u.UpdateAsync(fork);
        Assert.Equal((true, null), (switched.Cloned, switched.KeptAside));
        Assert.Equal(["mine", "overwatch"], Games());                // not mixed with diablo
        Assert.True((await u.UpdateAsync(fork)).NothingNew);
        Assert.True((await u.UpdateAsync(fork, "dev")).Cloned);      // another branch is a switch too
        await Assert.ThrowsAsync<BottleException>(() => u.UpdateAsync(Path.Combine(_dir, "nothing")));
        Assert.Equal(["mine", "overwatch"], Games());                // a wrong address changes nothing
        await u.UpdateAsync(Upstream);
        Assert.Equal(["diablo", "overwatch"], Games());              // and back, without mine
        Assert.Equal(1, Copies());

        // An own commit that was never pushed, then an edited file: both copies are kept.
        File.WriteAllText(Path.Combine(u.RecipesDir, "games", "own.yml"), "name: Own\nkind: game\n");
        Run(Clone, "add", "-A"); Run(Clone, "commit", "-q", "-m", "own");
        Assert.True(File.Exists(Path.Combine((await u.UpdateAsync(fork)).KeptAside!, "recipes", "games", "own.yml")));
        File.WriteAllText(Path.Combine(u.RecipesDir, "games", "mine.yml"), "edited");
        await Task.Delay(1100);                                      // the kept copies are named by the second
        Assert.Equal("edited", File.ReadAllText(Path.Combine((await u.UpdateAsync(Upstream)).KeptAside!, "recipes", "games", "mine.yml")));
    }

    [Fact]
    public async Task Without_git_another_repository_is_a_new_copy_too()
    {
        var web = new FakeGitHub();
        var u = new RecipeUpdater(Clone, () => null, web);
        await u.UpdateAsync(null);
        web.Files.Remove("recipes/games/overwatch.yml");
        web.Files["recipes/games/mine.yml"] = "name: Mine\nkind: game\n";
        var r = await u.UpdateAsync("me/gamey");
        Assert.Equal((true, null), (r.Cloned, r.KeptAside));
        Assert.Contains("https://codeload.github.com/me/gamey/tar.gz/refs/heads/main", web.Asked);
        Assert.False((await u.UpdateAsync("https://github.com/me/gamey.git")).Cloned);   // the same one, written differently
    }

    [Theory]
    [InlineData(null, "https://github.com/DarkNebula0/gamey")]
    [InlineData(" ", "https://github.com/DarkNebula0/gamey")]
    [InlineData("me/gamey", "https://github.com/me/gamey")]
    [InlineData("github.com/me/gamey/", "https://github.com/me/gamey")]
    [InlineData("https://github.com/me/gamey.git", "https://github.com/me/gamey")]
    [InlineData("git@github.com:me/gamey.git", "git@github.com:me/gamey.git")]
    [InlineData("https://example.org/r.git", "https://example.org/r.git")]
    [InlineData("/Users/me/r", "/Users/me/r")]
    public void An_address_can_be_written_short(string? typed, string address) => Assert.Equal(address, RecipeUpdater.Normalize(typed));

    [Fact]
    public void The_location_prefers_your_own_folders_and_gamey_app_brings_none()
    {
        var data = Path.Combine(_dir, "data");
        var app = Path.Combine(_dir, "Gamey.app", "Contents");
        Directory.CreateDirectory(Path.Combine(app, "MacOS"));
        Directory.CreateDirectory(Path.Combine(_dir, "recipes", "games"));   // a checkout the app lies in isn't its own
        var exe = Path.Combine(app, "MacOS") + "/";

        Assert.Equal(RecipeOrigin.Environment, RecipeLocation.Find(exe, "/mine", data).Origin);
        var none = RecipeLocation.Find(exe, "", data);
        Assert.Equal((RecipeOrigin.Managed, true, true), (none.Origin, none.Missing, none.Updatable));
        Directory.CreateDirectory(Path.Combine(data, "recipes-repo", "recipes"));
        Assert.False(RecipeLocation.Find(exe, "", data).Missing);
        Assert.Equal(RecipeOrigin.Checkout, RecipeLocation.Find(AppContext.BaseDirectory, "", data).Origin);   // this repository
    }
}
