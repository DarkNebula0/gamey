using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests.Engines;

public class RuntimeFetcherTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-fetch").FullName;
    private string Home => Path.Combine(_dir, "home");
    private string Recipes => Path.Combine(_dir, "recipes");
    private string Downloads => Path.Combine(_dir, "downloads");
    private const string FileName = "Game_Porting_Toolkit_4.0_beta_4.dmg";
    private readonly List<string> _opened = new();

    public RuntimeFetcherTests()
    {
        Directory.CreateDirectory(Path.Combine(Recipes, "runtimes"));
        Directory.CreateDirectory(Downloads);
        File.Copy(Path.Combine(TestPaths.RecipesRoot(), "runtimes", "d3dmetal.yml"), Path.Combine(Recipes, "runtimes", "d3dmetal.yml"));
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private RuntimeFetcher Fetcher(Func<string, Task>? open = null, TimeSpan? timeout = null) =>
        new(Home, Recipes, open ?? (url => { _opened.Add(url); return Task.CompletedTask; }), [Downloads], TimeSpan.FromMilliseconds(20), timeout ?? TimeSpan.FromSeconds(5));

    [Fact]
    public void A_finished_download_is_found_by_name()
    {
        Assert.Null(Fetcher().FindDownload(FileName));
        File.WriteAllText(Path.Combine(Downloads, FileName), "data");
        Assert.Equal(Path.Combine(Downloads, FileName), Fetcher().FindDownload(FileName));
    }

    [Theory]
    [InlineData(".crdownload")]
    [InlineData(".download")]
    public void A_file_the_browser_is_still_writing_does_not_count(string suffix)
    {
        File.WriteAllText(Path.Combine(Downloads, FileName), "partial");
        File.WriteAllText(Path.Combine(Downloads, FileName + suffix), "");
        Assert.Null(Fetcher().FindDownload(FileName));
    }

    [Fact]
    public void An_empty_file_does_not_count()
    {
        File.WriteAllBytes(Path.Combine(Downloads, FileName), []);
        Assert.Null(Fetcher().FindDownload(FileName));
    }

    [Fact]
    public async Task Something_already_imported_is_left_alone_and_the_browser_stays_closed()
    {
        var dir = new RuntimeStore(Home).DirFor("d3dmetal", "4.0-beta4");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "runtime.yml"), "x");
        var r = await Fetcher().GetAsync("d3dmetal", "4.0-beta4");
        Assert.True(r.AlreadyImported);
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task A_file_that_is_already_in_downloads_is_checked_and_imported_without_opening_the_browser()
    {
        File.WriteAllText(Path.Combine(Downloads, FileName), "not the real file");
        var ex = await Assert.ThrowsAsync<BottleException>(() => Fetcher().GetAsync("d3dmetal", "4.0-beta4"));
        Assert.Contains("checksum differs", ex.Message);   // wrong content: refused, never imported
        Assert.Empty(_opened);
        Assert.False(new RuntimeStore(Home).IsImported("d3dmetal", "4.0-beta4"));
    }

    [Fact]
    public async Task Without_the_file_the_recipes_link_is_opened_and_gamey_waits_for_the_download()
    {
        var statuses = new List<string>();
        var task = Fetcher().GetAsync("d3dmetal", "4.0-beta4", statuses.Add);
        await Task.Delay(150);
        Assert.Equal("https://developer.apple.com/download/all/?q=game%20porting%20toolkit", Assert.Single(_opened));
        File.WriteAllText(Path.Combine(Downloads, FileName), "arrived, but it is not Apple's file");
        var ex = await Assert.ThrowsAsync<BottleException>(() => task);
        Assert.Contains("checksum differs", ex.Message);
        Assert.Contains(statuses, s => s.Contains("Waiting for"));
    }

    [Fact]
    public async Task Waiting_gives_up_with_instructions()
    {
        var ex = await Assert.ThrowsAsync<BottleException>(() => Fetcher(timeout: TimeSpan.FromMilliseconds(100)).GetAsync("d3dmetal", "4.0-beta4"));
        Assert.Contains(FileName, ex.Message);
    }

    [Fact]
    public async Task Waiting_can_be_cancelled()
    {
        using var cts = new CancellationTokenSource(150);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Fetcher().GetAsync("d3dmetal", "4.0-beta4", null, cts.Token));
    }

    [Fact]
    public async Task Unknown_versions_and_runtimes_are_explained()
    {
        var v = await Assert.ThrowsAsync<BottleException>(() => Fetcher().GetAsync("d3dmetal", "9.9"));
        Assert.Contains("4.0-beta4", v.Message);
        await Assert.ThrowsAsync<BottleException>(() => Fetcher().GetAsync("nothing", "1"));
    }

    [Fact]
    public void Only_runtimes_that_need_importing_and_are_missing_are_reported()
    {
        var f = Fetcher();
        var used = new[] { new RuntimeUse { Name = "d3dmetal", Version = "4.0-beta4" }, new RuntimeUse { Name = "unknown", Version = "1" } };
        Assert.Equal("d3dmetal", Assert.Single(f.Missing(used)).Name);
        var dir = new RuntimeStore(Home).DirFor("d3dmetal", "4.0-beta4");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "runtime.yml"), "x");
        Assert.Empty(f.Missing(used));
    }

    [Fact]
    public void The_shipped_recipe_pins_the_apple_link_and_the_checksum_of_the_real_file()
    {
        var def = RuntimeDefinition.Load(Path.Combine(TestPaths.RecipesRoot(), "runtimes", "d3dmetal.yml"));
        var d = def.Versions["4.0-beta4"].Download!;
        Assert.Equal("login", d.Type);
        Assert.Equal(FileName, d.File);
        Assert.StartsWith("https://developer.apple.com/download/all/", d.Url);   // the direct link needs a paid account
        Assert.Contains(d.Steps, s => s.Contains(FileName));
        Assert.Matches("^[0-9a-f]{64}$", d.Sha256);
        Assert.Equal("Evaluation environment for Windows games 4.0 beta 4.dmg", Assert.Single(def.Versions["4.0-beta4"].Open));
    }

    [Fact]
    public void A_version_that_was_taken_down_counts_as_gone_until_somebody_has_it()
    {
        var used = new[] { new RuntimeUse { Name = "d3dmetal", Version = "4.0-beta3" }, new RuntimeUse { Name = "d3dmetal", Version = "4.0-beta4" } };
        Assert.Equal("4.0-beta3", Assert.Single(Fetcher().Gone(used)).Version);
        var dir = new RuntimeStore(Home).DirFor("d3dmetal", "4.0-beta3");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "runtime.yml"), "x");
        Assert.Empty(Fetcher().Gone(used));
    }
}
