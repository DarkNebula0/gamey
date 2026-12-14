using Gamey.Core.Language;
using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests.Language;

/// <summary>Feature versions in the editor: fx 1.0 (fx@1.0.yml), 1.2 (the current file) and 2.0 (fx@2.0.yml).</summary>
public class VersionEditorTests : IDisposable
{
    private readonly string _root = Path.Combine(Directory.CreateTempSubdirectory("gamey-vered").FullName, "recipes");
    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_root)!, true);

    public VersionEditorTests()
    {
        Write("features/fx.yml", Feature("1.2"));
        Write("features/fx@1.0.yml", Feature("1.0"));
        Write("features/fx@2.0.yml", Feature("2.0"));
        Write("features/other.yml", "name: Other\ndescription: Something else.\nkind: feature\nversion: 1\n");
    }

    private static string Feature(string version) => $"name: Fx\ndescription: Does fx {version}.\nkind: feature\nversion: {version}\nenvironment:\n  FX: \"{version}\"\n";

    private string Write(string rel, string text)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    private RecipeLanguageService Service() => new(new RecipeWorkspace(_root));

    private static (string Text, int Line, int Col) Cursor(string withBar)
    {
        var lines = withBar.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains('‸'));
        var col = lines[line].IndexOf('‸');
        lines[line] = lines[line].Remove(col, 1);
        return (string.Join('\n', lines), line, col);
    }

    private List<string> Labels(string withBar, string file = "game.yml")
    {
        var (text, line, col) = Cursor(withBar);
        return Service().Complete(Path.Combine(_root, file), text, line, col).Select(c => c.Label).ToList();
    }

    private string Game(string range = "") =>
        "name: Game\nkind: recipe\nuses:\n  - feature: fx\n" + (range.Length > 0 ? $"    version: \"{range}\"\n" : "");

    private string HintOn(string text, string file = "game.yml")
    {
        var path = Write(file, text);
        return Service().LineHints(text, path).Single(h => h.Line == 3).Label;
    }

    private void LockAt(string version) => Write("locks/game.yml",
        $"recipe: game\ntested: \"2026-12-12\"\nfeatures:\n  - feature: fx\n    version: {version}\n    hash: abc\n");

    // ---------------------------------------------------------------- the index

    [Fact]
    public void Versions_are_read_as_major_minor_and_variants_belong_to_their_feature()
    {
        var ws = new RecipeWorkspace(_root);
        Assert.Equal(new FixVersion(1, 2), ws.Find(KeyHints.Feature, "fx")!.Version);
        Assert.Equal(["2.0", "1.2", "1.0"], ws.Variants("fx").Select(e => e.Version!.Value.ToString()));
        Assert.True(ws.Variants("fx")[0].IsVariant);
        Assert.Equal("fx", ws.Variants("fx")[0].BaseName);
        Assert.DoesNotContain(ws.OfKind(KeyHints.Feature), e => e.Name.Contains('@'));
        Assert.Equal(new FixVersion(1, 0), ws.Find(KeyHints.Feature, "other")!.Version);
    }

    [Fact]
    public void A_feature_without_a_version_line_counts_as_1_0()
    {
        Write("features/plain.yml", "name: Plain\nkind: feature\n");
        Assert.Equal(new FixVersion(1, 0), new RecipeWorkspace(_root).Find(KeyHints.Feature, "plain")!.Version);
    }

    // ---------------------------------------------------------------- completion

    [Fact]
    public void Variants_are_not_offered_as_feature_names()
    {
        var labels = Labels("name: Game\nkind: recipe\nuses:\n  - feature: ‸");
        Assert.Contains("fx", labels);
        Assert.DoesNotContain("fx@1.0", labels);
    }

    [Fact]
    public void Version_is_offered_as_a_key_under_a_feature()
    {
        var labels = Labels("name: Game\nkind: recipe\nuses:\n  - feature: fx\n    ‸");
        Assert.Contains("version", labels);
        Assert.Contains("options", labels);
    }

    [Fact]
    public void A_features_version_completes_ranges_then_exact_versions()
    {
        var (text, line, col) = Cursor("name: Game\nkind: recipe\nuses:\n  - feature: fx\n    version: ‸");
        var items = Service().Complete(Path.Combine(_root, "game.yml"), text, line, col).OrderBy(c => c.SortText).ToList();
        Assert.Equal(["^2", "^1", "^1.2", "2.0", "1.2", "1.0"], items.Select(c => c.Label));
        Assert.Contains("now 1.2", items.Single(c => c.Label == "^1").Detail);
        Assert.Contains("older locks", items.Single(c => c.Label == "1.0").Detail);
        Assert.Equal("\"1.0\"", items.Single(c => c.Label == "1.0").Insert);
    }

    [Fact]
    public void Extends_completes_a_feature_then_its_versions()
    {
        Assert.Contains("fx", Labels("name: Plus\nkind: feature\nextends: ‸", "features/plus.yml"));
        var (text, line, col) = Cursor("name: Plus\nkind: feature\nextends: fx ^‸");
        var items = Service().Complete(Path.Combine(_root, "features", "plus.yml"), text, line, col);
        Assert.Contains(items, c => c.Label == "^1");
        Assert.All(items, c => Assert.Equal("extends: fx ".Length, c.ReplaceStart));
    }

    // ---------------------------------------------------------------- the hint at the end of the line

    [Fact]
    public void The_hint_shows_the_version_a_line_gets_and_a_newer_one()
    {
        Assert.StartsWith("↗ feature 2.0 ·", HintOn(Game()));
        Assert.StartsWith("↗ feature 1.2 (^1.0), 2.0 available ·", HintOn(Game("^1")));
        Assert.StartsWith("↗ feature 1.0 (1.0), 2.0 available ·", HintOn(Game("1.0")));
        Assert.Contains("no version fits ^3.0", HintOn(Game("^3")));
    }

    [Fact]
    public void The_hint_shows_the_version_the_setups_lock_names()
    {
        LockAt("1.0");
        Assert.StartsWith("↗ feature 1.0 locked, 2.0 available ·", HintOn(Game("^1")));
        Assert.StartsWith("↗ feature 2.0 ·", HintOn(Game(), "features/uses-fx.yml"));   // the lock belongs to the setup game.yml only
    }

    // ---------------------------------------------------------------- hover and go-to

    [Fact]
    public void Hover_on_a_feature_lists_its_versions_and_the_locks_on_them()
    {
        LockAt("1.0");
        var path = Write("game.yml", Game());
        var card = Service().Hover(path, Game(), 3, "  - feature: f".Length)!;
        Assert.Contains("`2.0` (fx@2.0.yml)", card);
        Assert.Contains("`1.2` (current)", card);
        Assert.Contains("`1.0` (fx@1.0.yml): locked by game", card);
    }

    [Fact]
    public void Hover_names_a_locked_version_that_has_no_file()
    {
        LockAt("1.1");
        var card = Service().Hover(Write("game.yml", Game()), Game(), 3, "  - feature: f".Length)!;
        Assert.Contains("`1.1`: ⚠ no file, but locked by game", card);
    }

    [Theory]
    [InlineData("^1", "the newest 1.x, at least 1.0", "**1.2**")]
    [InlineData("1.0", "exactly 1.0", "**1.0**")]
    [InlineData("^3", "the newest 3.x", "No version of fx fits")]
    [InlineData("~1", "isn't a version range", "")]
    public void Hover_on_a_range_says_what_it_means_and_what_it_picks(string range, string means, string picks)
    {
        var text = Game(range);
        var hover = Service().Hover(Write("game.yml", text), text, 4, "    version: \"".Length + 1)!;
        Assert.Contains(means, hover);
        Assert.Contains(picks, hover);
    }

    [Fact]
    public void Hover_on_a_range_follows_the_lock()
    {
        LockAt("1.0");
        var text = Game("^1");
        var hover = Service().Hover(Write("game.yml", text), text, 4, "    version: \"".Length + 1)!;
        Assert.Contains("uses **1.0**, because this setup's lock names it", hover);
    }

    [Theory]
    [InlineData("", "fx@2.0.yml")]
    [InlineData("^1", "fx.yml")]
    [InlineData("1.0", "fx@1.0.yml")]
    public void Go_to_opens_the_version_file_the_line_gets(string range, string file)
    {
        var text = Game(range);
        var loc = Service().Definition(text, 3, "  - feature: f".Length, Write("game.yml", text))!;
        Assert.Equal(file, Path.GetFileName(loc.File));
    }

    [Fact]
    public void Go_to_follows_the_lock()
    {
        LockAt("1.0");
        var text = Game("^1");
        Assert.Equal("fx@1.0.yml", Path.GetFileName(Service().Definition(text, 3, "  - feature: f".Length, Write("game.yml", text))!.File));
    }

    [Fact]
    public void Extends_links_to_its_base_feature_counts_as_a_use_and_goes_to_the_right_version()
    {
        var text = "name: Plus\nkind: feature\nextends: fx 1.0\n";
        var path = Write("features/plus.yml", text);
        var svc = Service();
        var link = Assert.Single(svc.Links(text));
        Assert.Equal(("fx", 2), (link.Name, link.Line));
        Assert.Equal("fx@1.0.yml", Path.GetFileName(svc.Definition(text, 2, "extends: f".Length, path)!.File));
        Assert.Contains(svc.Workspace.UsedBy(KeyHints.Feature, "fx"), u => u.By.Name == "plus");
    }

    [Fact]
    public void Version_help_explains_ranges_under_uses_and_major_minor_on_a_feature()
    {
        var svc = Service();
        var text = Game("^1");
        Assert.Contains("^1 (the newest 1.x)", svc.Hover(Write("game.yml", text), text, 4, 5)!);
        Assert.Contains("major.minor", svc.Hover(Path.Combine(_root, "features", "fx.yml"), Feature("1.2"), 3, 2)!);
    }
}
