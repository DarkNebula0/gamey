using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>Debug tags (`debug:` in features): checked, found by short or full name, applied last, and able to bring their feature in.</summary>
public class DebugTagResolverTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gamey-debug").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private void Write(string rel, string text)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    private ResolveResult Run(string rel, params string[] tags)
    {
        var path = Path.Combine(_root, rel);
        return new RecipeResolver(_root).Resolve(File.ReadAllText(path), path, [], tags);
    }

    public DebugTagResolverTests()
    {
        Write("features/shim.yml", """
            name: shim
            kind: feature
            native:
              - name: my-shim
                source: |
                  int x;
            environment:
              SHIM_MODE: log
            debug:
              pipelines:
                description: Logs pipelines.
                kind: log
                environment:
                  SHIM_LOG_PIPELINES: "1"
              mode-zero:
                description: Changes the mode.
                kind: flag
                environment:
                  SHIM_MODE: zero
            """);
        Write("features/other.yml", "name: other\nkind: feature\ndebug:\n  pipelines:\n    description: Same name elsewhere.\n    environment:\n      OTHER: \"1\"\n");
        Write("features/base.yml", "name: base\nkind: feature\nenvironment:\n  BASE: \"1\"\n");
        Write("game.yml", "name: game\nuses:\n  - feature: base\nenvironment:\n  SHIM_MODE: recipe\n");
    }

    [Fact]
    public void Without_tags_nothing_of_the_tags_feature_is_applied()
    {
        var r = Run("game.yml");
        Assert.Empty(r.Diagnostics);
        Assert.Null(r.Get("environment.SHIM_LOG_PIPELINES"));
        Assert.Empty(r.Natives);
        Assert.Empty(r.DebugTags);
    }

    [Fact]
    public void A_tag_brings_its_feature_in_and_wins_over_the_recipe()
    {
        var r = Run("game.yml", "shim:mode-zero");

        Assert.Empty(r.Diagnostics);
        Assert.Equal("zero", r.Get("environment.SHIM_MODE"));                 // tag beats the recipe's own value
        Assert.Single(r.Natives);                                            // the feature's native library came along
        Assert.Contains(r.Features, f => f.Name == "shim");
        Assert.Equal(["shim:mode-zero"], r.DebugTags);
        Assert.Contains(r.Tree.Children.SelectMany(c => c.Children), c => c.Note == "brought in by debug tag shim:mode-zero");
    }

    [Fact]
    public void Short_names_work_when_unique_and_ambiguous_ones_are_refused()
    {
        Assert.Equal(["shim:mode-zero"], Run("game.yml", "mode-zero").DebugTags);
        var ambiguous = Run("game.yml", "pipelines");
        Assert.Contains(ambiguous.Diagnostics, d => d.Severity == Severity.Error && d.File == RecipeResolver.DebugTagsLabel
            && d.Message.Contains("shim:pipelines") && d.Message.Contains("other:pipelines"));
        Assert.Equal("1", Run("game.yml", "shim:pipelines").Get("environment.SHIM_LOG_PIPELINES"));
    }

    [Fact]
    public void Unknown_tags_get_a_suggestion()
    {
        var r = Run("game.yml", "mode-zer");
        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains("no debug tag 'mode-zer'") && d.Message.Contains("mode-zero"));
    }

    [Fact]
    public void The_catalog_lists_every_tag_with_kind_and_description()
    {
        var all = new RecipeResolver(_root).DebugCatalog();
        Assert.Equal(["other:pipelines", "shim:mode-zero", "shim:pipelines"], all.Select(t => t.FullName).Order());
        Assert.Equal("log", all.Single(t => t.FullName == "other:pipelines").Kind);          // kind defaults to log
        Assert.Equal("flag", all.Single(t => t.FullName == "shim:mode-zero").Kind);
    }

    [Theory]
    [InlineData("  bad:\n    kind: log\n    environment:\n      X: \"1\"\n", "has no description")]
    [InlineData("  bad:\n    description: x\n    kind: maybe\n", "kind must be log")]
    [InlineData("  bad:\n    description: x\n    registry: {}\n", "Unknown setting")]
    public void Bad_tags_are_reported(string body, string message)
    {
        Write("features/broken.yml", "name: broken\nkind: feature\ndebug:\n" + body);
        var file = Path.Combine(_root, "features", "broken.yml");
        var r = new RecipeResolver(_root).Resolve(File.ReadAllText(file), file);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains(message));
    }
}
