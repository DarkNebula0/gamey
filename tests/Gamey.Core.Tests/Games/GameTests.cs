using Gamey.Core.Games;
using Gamey.Core.Icons;
using Gamey.Core.Recipes;

namespace Gamey.Core.Tests.Games;

public class GameDefinitionTests
{
    private static string Root() => TestPaths.RecipesRoot();

    private static GameDefinition Parse(string yaml) => GameDefinition.Parse(yaml, Path.Combine(Root(), "games", "x.yml"));

    [Fact]
    public void The_overwatch_game_is_valid_and_points_at_real_recipes()
    {
        var g = GameDefinition.LoadAll(Root()).Single(x => x.Id == "overwatch");
        Assert.Empty(g.Validate(Root()));
        Assert.Equal("overwatch-battlenet", g.Pick(null)!.Recipe);
        Assert.Equal("overwatch-steam", g.Pick("steam")!.Recipe);
        Assert.Null(g.Pick("Epic"));
    }

    [Fact]
    public void An_install_pointing_at_a_missing_recipe_suggests_the_close_name()
    {
        var p = Parse("name: X\nkind: game\ninstalls:\n  - name: A\n    recipe: overwatch-battlnet\n").Validate(Root());
        var e = Assert.Single(p, x => x.IsError);
        Assert.Contains("overwatch-battlnet", e.Message);
        Assert.Contains("overwatch-battlenet", e.Hint);
    }

    [Fact]
    public void A_debug_template_recipe_is_a_valid_install_target()
    {
        var p = Parse("name: X\nkind: game\ninstalls:\n  - name: A\n    recipe: debug-mouse\n").Validate(Root());
        Assert.DoesNotContain(p, x => x.IsError);
    }

    [Fact]
    public void A_game_without_installs_or_name_is_an_error()
    {
        var p = Parse("kind: game\n").Validate(Root());
        Assert.Contains(p, x => x.IsError && x.Message.Contains("no name"));
        Assert.Contains(p, x => x.IsError && x.Message.Contains("no way to install"));
    }

    [Fact]
    public void Games_open_in_the_studio_with_the_same_checks_and_typos_are_hinted()
    {
        var file = Path.Combine(Root(), "games", "overwatch.yml");
        var text = File.ReadAllText(file).Replace("installs:", "instals:");
        var r = new RecipeResolver(Root()).Resolve(text, file);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("instals") && d.Hint!.Contains("installs"));
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("no way to install"));
    }

    [Fact]
    public void A_bad_recipe_inside_a_game_is_reported_when_the_game_is_opened()
    {
        var file = Path.Combine(Root(), "games", "overwatch.yml");
        var text = File.ReadAllText(file).Replace("overwatch-steam", "overwatch-stem");
        var r = new RecipeResolver(Root()).Resolve(text, file);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("overwatch-stem"));
    }

    [Fact]
    public void Every_kind_accepts_icon_lines_without_complaint()
    {
        var file = Path.Combine(Root(), "features", "metal.yml");
        var text = File.ReadAllText(file).Replace("kind: feature", "kind: feature\nicon: data:image/png;base64,iVBORw0KGgo=\nicon_sha256: abc");
        var r = new RecipeResolver(Root()).Resolve(text, file);
        Assert.DoesNotContain(r.Diagnostics, d => d.Message.Contains("Unknown setting"));
    }
}

public class IconTests
{
    private static readonly string Png = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);

    [Theory]
    [InlineData(null, IconKind.None)]
    [InlineData("", IconKind.None)]
    [InlineData("icons/ow.png", IconKind.File)]
    [InlineData("https://example.com/a.png", IconKind.Url)]
    [InlineData("data:image/png;base64,AAAA", IconKind.DataUri)]
    [InlineData("http://example.com/a.png", IconKind.None)]
    [InlineData("ftp://example.com/a.png", IconKind.None)]
    public void Classifies_what_the_icon_line_points_at(string? value, IconKind kind) =>
        Assert.Equal(kind, IconSource.Classify(value).Kind);

    [Fact]
    public void Files_cannot_escape_the_recipes_folder()
    {
        var file = Path.Combine(TestPaths.RecipesRoot(), "games", "overwatch.yml");
        Assert.Null(IconSource.ResolveFile("../../../etc/passwd", file));
        Assert.Null(IconSource.ResolveFile("/etc/passwd", file));
        Assert.NotNull(IconSource.ResolveFile("icons/ow.png", file));
        Assert.Contains("must stay inside", IconSource.Describe("../../x.png", file));
    }

    [Fact]
    public void Only_small_real_images_are_accepted_as_embedded_icons()
    {
        Assert.NotNull(IconSource.DecodeDataUri($"data:image/png;base64,{Png}"));
        Assert.Null(IconSource.DecodeDataUri($"data:text/html;base64,{Png}"));
        Assert.Null(IconSource.DecodeDataUri("data:image/png;base64,!!!notbase64"));
        Assert.Null(IconSource.DecodeDataUri("data:image/png,rawtext"));
        Assert.Null(IconSource.DecodeDataUri("data:image/png;base64," + Convert.ToBase64String(new byte[IconSource.MaxBytes + 1])));
    }

    private static string TempHome() => Directory.CreateTempSubdirectory("gamey-icons").FullName;

    [Fact]
    public async Task Constructing_the_cache_touches_neither_disk_nor_network()
    {
        var home = TempHome();
        var calls = 0;
        _ = new IconCache(home, (_, _) => { calls++; return Task.FromResult<byte[]?>(null); });
        Assert.Equal(0, calls);
        Assert.False(Directory.Exists(Path.Combine(home, "cache")));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_link_is_downloaded_once_then_served_from_the_cache()
    {
        var bytes = new byte[] { 1, 2, 3, 4 };
        var calls = 0;
        var cache = new IconCache(TempHome(), (_, _) => { calls++; return Task.FromResult<byte[]?>(bytes); });
        Assert.Equal(bytes, await cache.LoadAsync("https://example.com/a.png", null, "x.yml"));
        Assert.Equal(bytes, await cache.LoadAsync("https://example.com/a.png", null, "x.yml"));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_wrong_sha256_gives_no_icon_and_is_not_cached()
    {
        var calls = 0;
        var cache = new IconCache(TempHome(), (_, _) => { calls++; return Task.FromResult<byte[]?>([1, 2, 3]); });
        Assert.Null(await cache.LoadAsync("https://example.com/a.png", new string('0', 64), "x.yml"));
        Assert.Null(await cache.LoadAsync("https://example.com/a.png", new string('0', 64), "x.yml"));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task The_right_sha256_is_accepted()
    {
        byte[] bytes = [9, 8, 7];
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        var cache = new IconCache(TempHome(), (_, _) => Task.FromResult<byte[]?>(bytes));
        Assert.Equal(bytes, await cache.LoadAsync("https://example.com/a.png", sha, "x.yml"));
    }

    [Fact]
    public async Task Network_failures_and_oversized_downloads_fall_back_quietly()
    {
        var failing = new IconCache(TempHome(), (_, _) => throw new HttpRequestException("offline"));
        Assert.Null(await failing.LoadAsync("https://example.com/a.png", null, "x.yml"));
        var huge = new IconCache(TempHome(), (_, _) => Task.FromResult<byte[]?>(new byte[IconSource.MaxBytes + 1]));
        Assert.Null(await huge.LoadAsync("https://example.com/a.png", null, "x.yml"));
        Assert.Null(await huge.LoadAsync("http://example.com/a.png", null, "x.yml"));
    }

    [Fact]
    public async Task Embedded_and_file_icons_need_no_network()
    {
        var cache = new IconCache(TempHome(), (_, _) => throw new InvalidOperationException("no network wanted"));
        Assert.NotNull(await cache.LoadAsync($"data:image/png;base64,{Png}", null, "x.yml"));
        var dir = Directory.CreateTempSubdirectory("gamey-iconfile").FullName;
        Directory.CreateDirectory(Path.Combine(dir, "features"));
        File.WriteAllBytes(Path.Combine(dir, "a.png"), [1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, await cache.LoadAsync("a.png", null, Path.Combine(dir, "x.yml")));
    }
}

public class RecipeGroupTests
{
    [Fact]
    public void Games_come_first_and_every_kind_has_a_section_title_and_folder()
    {
        Assert.Equal("game", RecipeGroups.Order[0]);
        Assert.Equal(KeyHints.Kinds.Length, RecipeGroups.Order.Length);
        foreach (var k in KeyHints.Kinds) Assert.Contains(k, RecipeGroups.Order);
        Assert.Equal("", RecipeGroups.Folder("recipe"));
        Assert.Equal("games", RecipeGroups.Folder("game"));
        Assert.All(RecipeGroups.Order, k => Assert.NotEqual(k, RecipeGroups.Title(k)));
    }

    [Theory]
    [InlineData("Overwatch 2", "O2")]
    [InlineData("Overwatch 2 (Battle.net)", "O2")]
    [InlineData("metal", "M")]
    [InlineData("Raw mouse input", "RM")]
    [InlineData("", "?")]
    [InlineData("– –", "?")]
    [InlineData("?", "?")]
    [InlineData("?? Tools", "T")]
    public void Initials_are_one_or_two_letters(string name, string expected) => Assert.Equal(expected, RecipeGroups.Initials(name));

    [Fact]
    public void A_name_always_gets_the_same_colour()
    {
        Assert.Equal(RecipeGroups.Hue("Overwatch 2"), RecipeGroups.Hue("overwatch 2"));
        Assert.InRange(RecipeGroups.Hue("anything"), 0, 359);
    }
}
