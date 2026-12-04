using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>`native:` in features, and features one bottle switches on for itself (extra_features).</summary>
public class NativeAndBottleFeatureResolverTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gamey-native").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private string Write(string rel, string text)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    private ResolveResult Run(string rel, params FeatureUse[] extra)
    {
        var path = Path.Combine(_root, rel);
        return new RecipeResolver(_root).Resolve(File.ReadAllText(path), path, extra);
    }

    private const string Shim = """
        name: shim
        kind: feature
        native:
          - name: my-shim
            arch: x86_64
            source: |
              int answer(void) { return 42; }
        environment:
          DYLD_INSERT_LIBRARIES: "{native:my-shim}"
        """;

    [Fact]
    public void A_native_library_is_collected_with_its_source_and_fingerprint()
    {
        Write("features/shim.yml", Shim);
        Write("game.yml", "name: game\nuses:\n  - feature: shim\n");

        var r = Run("game.yml");

        Assert.Empty(r.Diagnostics);
        var lib = Assert.Single(r.Natives);
        Assert.Equal(("my-shim", "shim", "x86_64", "c", "dylib"), (lib.Name, lib.Feature, lib.Arch, lib.Language, lib.Output));
        Assert.Contains("return 42", lib.Source);
        Assert.Equal(64, lib.Sha256.Length);
        Assert.Equal("{native:my-shim}", r.Get("environment.DYLD_INSERT_LIBRARIES"));   // filled in at start, not here
    }

    [Theory]
    [InlineData("    source: shim.c\n", "not a file name")]
    [InlineData("", "has no source")]
    [InlineData("    arch: ppc\n    source: |\n      int x;\n", "arch must be")]
    [InlineData("    language: rust\n    source: |\n      fn x() {}\n", "only  language: c")]
    public void Bad_native_entries_are_errors(string body, string message)
    {
        Write("features/bad.yml", "name: bad\nkind: feature\nnative:\n  - name: x\n" + body);
        Write("game.yml", "name: game\nuses:\n  - feature: bad\n");

        var r = Run("game.yml");

        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains(message));
        Assert.Empty(r.Natives);
    }

    [Fact]
    public void Two_different_libraries_with_one_name_are_an_error()
    {
        Write("features/a.yml", "name: a\nkind: feature\nnative:\n  - name: same\n    source: |\n      int a;\n");
        Write("features/b.yml", "name: b\nkind: feature\nnative:\n  - name: same\n    source: |\n      int b;\n");
        Write("game.yml", "name: game\nuses:\n  - feature: a\n  - feature: b\n");

        Assert.Contains(Run("game.yml").Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains("Two different native libraries"));
    }

    [Fact]
    public void A_bottles_own_feature_comes_after_the_recipe_and_wins()
    {
        Write("features/shim.yml", Shim + "\n  WHO: shim\n");
        Write("game.yml", "name: game\nenvironment:\n  WHO: recipe\n");

        var plain = Run("game.yml");
        var withShim = Run("game.yml", new FeatureUse { Name = "shim" });

        Assert.Equal("recipe", plain.Get("environment.WHO"));
        Assert.Empty(plain.Natives);
        Assert.Equal("shim", withShim.Get("environment.WHO"));
        Assert.Single(withShim.Natives);
        Assert.Contains(withShim.Features, f => f.Name == "shim");
        Assert.Contains(withShim.Tree.Children, c => c.Note == "this bottle only");
        Assert.Contains(withShim.Files, f => f.EndsWith("shim.yml"));                 // recorded in the lock like any other file
    }

    [Fact]
    public void A_missing_bottle_feature_is_reported_against_bottle_yml()
    {
        Write("game.yml", "name: game\n");
        var r = Run("game.yml", new FeatureUse { Name = "nope" });
        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Error && d.File == RecipeResolver.BottleFeaturesLabel && d.Message.Contains("no feature called 'nope'"));
    }
}
