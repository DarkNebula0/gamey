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

    [Fact]
    public void Features_that_insert_a_library_add_up_instead_of_replacing_each_other()
    {
        Write("features/shim.yml", Shim);
        Write("features/pad.yml", "name: pad\nkind: feature\nenvironment:\n  DYLD_INSERT_LIBRARIES: \"{bottle}/pad.dylib\"\n  OTHER: pad\n");
        Write("game.yml", "name: game\nuses:\n  - feature: shim\n  - feature: pad\nenvironment:\n  DYLD_INSERT_LIBRARIES: \"/x.dylib:{bottle}/pad.dylib\"\n  OTHER: game\n");

        var r = Run("game.yml");

        Assert.Empty(r.Diagnostics);
        Assert.Equal("{native:my-shim}:{bottle}/pad.dylib:/x.dylib", r.Get("environment.DYLD_INSERT_LIBRARIES"));   // each once
        Assert.Equal(3, r.Effective.Single(e => e.Path == "environment.DYLD_INSERT_LIBRARIES").Values.Count);        // inspect names every source
        Assert.Equal("game", r.Get("environment.OTHER"));                                                            // everything else: the last one wins
        Assert.Equal("{native:my-shim}:{bottle}/pad.dylib:/x.dylib", Gamey.Core.Bottles.BottleSettings.From(r).Environment["DYLD_INSERT_LIBRARIES"]);
    }

    [Fact]
    public void Two_built_libraries_both_stay_whole()
    {
        Write("features/one.yml", "name: one\nkind: feature\nnative:\n  - name: one-lib\n    source: int a;\nenvironment:\n  DYLD_INSERT_LIBRARIES: \"{native:one-lib}\"\n");
        Write("features/two.yml", "name: two\nkind: feature\nnative:\n  - name: two-lib\n    source: int b;\nenvironment:\n  DYLD_INSERT_LIBRARIES: \"{native:two-lib}\"\n");
        Write("game.yml", "name: game\nuses:\n  - feature: one\n  - feature: two\n");
        var r = Run("game.yml");
        Assert.Equal("{native:one-lib}:{native:two-lib}", r.Get("environment.DYLD_INSERT_LIBRARIES"));
    }

    [Fact]
    public void A_windows_program_is_collected_under_the_file_name_it_asks_for()
    {
        Write("features/stub.yml", "name: stub\nkind: feature\nnative:\n  - name: steam\n    output: exe\n    file: steam.exe\n    source: |\n      int main(void) { return 0; }\n");
        Write("game.yml", "name: game\nuses:\n  - feature: stub\n");

        var r = Run("game.yml");

        Assert.Empty(r.Diagnostics);
        var lib = Assert.Single(r.Natives);
        Assert.Equal(("exe", "steam.exe"), (lib.Output, lib.File));
        Assert.NotEqual(new NativeLibrary { Name = "steam", Output = "dylib", Source = lib.Source }.Sha256, lib.Sha256);
    }

    [Fact]
    public void A_windows_program_without_a_file_gets_its_name_plus_exe()
    {
        Write("features/stub.yml", "name: stub\nkind: feature\nnative:\n  - name: helper\n    output: exe\n    source: |\n      int main(void) { return 0; }\n");
        Write("game.yml", "name: game\nuses:\n  - feature: stub\n");

        Assert.Equal("helper.exe", Assert.Single(Run("game.yml").Natives).File);
    }

    [Theory]
    [InlineData("    output: exe\n    install: C:\\windows\\system32\n    source: |\n      int x;\n", true)]
    [InlineData("    output: exe\n    install: D:\\x\n    source: |\n      int x;\n", false)]
    [InlineData("    output: exe\n    install: C:\\..\\x\n    source: |\n      int x;\n", false)]
    [InlineData("    install: C:\\windows\n    source: |\n      int x;\n", false)]
    public void Install_takes_a_folder_on_C_for_a_windows_program(string body, bool ok)
    {
        Write("features/i.yml", "name: i\nkind: feature\nnative:\n  - name: x\n" + body);
        Write("game.yml", "name: game\nuses:\n  - feature: i\n");

        var r = Run("game.yml");

        Assert.Equal(ok, r.Diagnostics.All(d => d.Severity != Severity.Error));
        Assert.Equal(ok, r.Natives.Count == 1);
    }

    [Theory]
    [InlineData("    output: exe\n    file: ../steam.exe\n    source: |\n      int x;\n", "plain file name")]
    [InlineData("    output: exe\n    arch: arm64\n    source: |\n      int x;\n", "built for x86_64")]
    [InlineData("    file: a.exe\n    source: |\n      int x;\n", "only goes with")]
    [InlineData("    output: msi\n    source: |\n      int x;\n", "output must be")]
    public void Bad_windows_program_entries_are_errors(string body, string message)
    {
        Write("features/bad.yml", "name: bad\nkind: feature\nnative:\n  - name: x\n" + body);
        Write("game.yml", "name: game\nuses:\n  - feature: bad\n");

        var r = Run("game.yml");

        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains(message));
        Assert.Empty(r.Natives);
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
