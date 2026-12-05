using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>Features, patches and engines resolved in a throwaway recipes folder.</summary>
public class FeatureResolverTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gamey-feat").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private const string Sha1 = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string Sha2 = "2222222222222222222222222222222222222222222222222222222222222222";

    private string Write(string rel, string text)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    private void Engine(string id = "eng", string baseId = "base-1", string provides = "[]") => Write($"engines/{id}.yml", $"""
        name: Test engine
        kind: engine
        base:
          id: {baseId}
          url: https://example.invalid/src.tar.gz
          sha256: {Sha1}
          subtree: sources/wine
        provides: {provides}
        build:
          - name: configure
            run: ./configure
        """);

    private void Patch(string id, string sha = Sha1, string baseId = "base-1", string extra = "") => Write($"patches/{id}.yml", $"""
        name: Patch {id}
        kind: patch
        base: {baseId}
        license: LGPL-2.1-or-later
        source:
          url: https://example.invalid/{id}.patch
          sha256: {sha}
        {extra}
        """);

    private ResolveResult Run(string rel)
    {
        var path = Path.Combine(_root, rel);
        return new RecipeResolver(_root).Resolve(File.ReadAllText(path), path);
    }

    [Fact]
    public void Features_nest_apply_options_and_keep_provenance()
    {
        Write("features/inner.yml", "name: inner\nkind: feature\nenvironment:\n  A: inner\n  B: inner\n");
        Write("features/outer.yml", """
            name: outer
            kind: feature
            uses:
              - feature: inner
            environment:
              B: outer
            options:
              extra:
                environment:
                  C: from-option
            """);
        Write("game.yml", "name: g\nuses:\n  - feature: outer\n    options: [extra]\nenvironment:\n  A: game\n");
        var r = Run("game.yml");
        Assert.Empty(r.Diagnostics);
        Assert.Equal("game", r.Get("environment.A"));                                         // the recipe wins
        Assert.Equal("outer", r.Get("environment.B"));                                        // outer feature beats the one it uses
        Assert.Equal("from-option", r.Get("environment.C"));
        Assert.EndsWith("outer.yml#extra", r.Effective.Single(e => e.Path == "environment.C").Last.File);
        Assert.Equal(new[] { "outer", "inner" }, r.Features.Select(f => f.Name).OrderByDescending(x => x));
        Assert.Equal(new[] { "extra" }, r.Features.Single(f => f.Name == "outer").Options);
    }

    [Fact]
    public void A_feature_used_twice_is_included_once_but_collects_options()
    {
        Write("features/f.yml", "name: f\nkind: feature\nlaunch:\n  arguments: [--hi]\noptions:\n  a:\n    environment: {A: \"1\"}\n  b:\n    environment: {B: \"1\"}\n");
        Write("features/g.yml", "name: g\nkind: feature\nuses:\n  - feature: f\n    options: [b]\n");
        Write("game.yml", "name: x\nuses:\n  - feature: f\n    options: [a]\n  - feature: g\n");
        var r = Run("game.yml");
        Assert.Empty(r.Diagnostics);
        Assert.Single(r.Effective.Single(e => e.Path == "launch.arguments").Values);       // not appended twice
        Assert.Equal("1", r.Get("environment.A"));
        Assert.Equal("1", r.Get("environment.B"));
        Assert.Equal(new[] { "a", "b" }, r.Features.Single(f => f.Name == "f").Options.Order());
    }

    [Fact]
    public void Unknown_feature_and_option_get_suggestions()
    {
        Write("features/metal.yml", "name: m\nkind: feature\noptions:\n  hud:\n    environment: {H: \"1\"}\n");
        Write("game.yml", "name: g\nuses:\n  - feature: metl\n  - feature: metal\n    options: [hdu]\n");
        var d = Run("game.yml").Diagnostics;
        Assert.Contains(d, x => x.Message.Contains("no feature called 'metl'") && x.Hint!.Contains("Did you mean 'metal'?"));
        Assert.Contains(d, x => x.Message.Contains("'hdu' is not an option") && x.Hint!.Contains("Did you mean 'hud'?"));
    }

    [Fact]
    public void Wrong_kind_is_explained()
    {
        Write("looks-like-recipe.yml", "name: x\nkind: feature\n");           // a recipe-folder file that is really a feature
        Write("features/looks-like-feature.yml", "name: y\nkind: recipe\n");   // a feature-folder file that is really a recipe
        Write("a.yml", "name: a\nuses:\n  - recipe: looks-like-recipe\n");
        Write("b.yml", "name: b\nuses:\n  - feature: looks-like-feature\n");
        var a = Assert.Single(Run("a.yml").Diagnostics);
        Assert.Equal("'looks-like-recipe' is a feature, not a recipe.", a.Message);
        Assert.Equal("Write it as:  - feature: looks-like-recipe", a.Hint);
        Assert.Equal(3, a.Line);
        Assert.Equal("'looks-like-feature' is a recipe, not a feature.", Assert.Single(Run("b.yml").Diagnostics).Message);
    }

    [Fact]
    public void Lists_append_across_recipe_and_features_and_registry_is_flattened()
    {
        Write("features/f.yml", """
            name: f
            kind: feature
            launch:
              arguments: [--one, --two]
            setup:
              - install_from_file: a.exe
            registry:
              HKCU\Software\X:
                Name: Value
            """);
        Write("game.yml", "name: g\nuses:\n  - feature: f\nlaunch:\n  program: C:\\a.exe\n  arguments: --three\nsetup:\n  - install_from_file: b.exe\n");
        var r = Run("game.yml");
        Assert.Empty(r.Diagnostics);
        Assert.Equal(new[] { "--one", "--two", "--three" }, r.Effective.Single(e => e.Path == "launch.arguments").Values.Select(v => v.Text));
        Assert.Equal(new[] { "install_from_file a.exe", "install_from_file b.exe" }, r.Effective.Single(e => e.Path == "setup").Values.Select(v => v.Text));
        Assert.Equal("Value", r.Get(@"registry[HKCU\Software\X].Name"));
    }

    [Fact]
    public void Patches_are_ordered_by_after_and_dependencies_are_added()
    {
        Engine();
        Patch("canvas");
        Patch("mouse", Sha2, extra: "after: [canvas]");
        Patch("audio", Sha2);
        Write("features/a.yml", "name: a\nkind: feature\npatches:\n  - patch: mouse\n");
        Write("features/b.yml", "name: b\nkind: feature\npatches:\n  - patch: audio\n  - patch: canvas\n");
        Write("game.yml", "name: g\nengine: eng\nuses:\n  - feature: a\n  - feature: b\n");
        var r = Run("game.yml");
        Assert.Empty(r.Diagnostics);
        Assert.Equal(new[] { "canvas", "mouse", "audio" }, r.Patches.Select(p => p.Name));     // canvas first because mouse comes after it
        Assert.True(r.Patches[0].AddedAsDependency);
        Assert.Equal(new[] { "canvas", "mouse", "audio" }, r.Effective.Single(e => e.Path == "engine.patches").Values.Select(v => v.Text));
    }

    [Fact]
    public void Patch_problems_are_plain_language()
    {
        Engine();
        Patch("nohash", sha: "abc");
        Patch("loop-a", extra: "after: [loop-b]");
        Patch("loop-b", extra: "after: [loop-a]");
        Write("features/f.yml", "name: f\nkind: feature\npatches:\n  - patch: nohash\n  - patch: nope\n  - patch: loop-a\n");
        Write("game.yml", "name: g\nengine: eng\nuses:\n  - feature: f\n");
        var d = Run("game.yml").Diagnostics;
        Assert.Contains(d, x => x.Message.Contains("needs its sha256"));
        Assert.Contains(d, x => x.Message.Contains("no patch called 'nope'"));
        Assert.Contains(d, x => x.Message.Contains("wait for each other in a loop"));
    }

    [Fact]
    public void Patches_need_an_engine_in_a_recipe_but_not_when_a_feature_is_opened_alone()
    {
        Engine();
        Patch("p");
        Write("features/f.yml", "name: f\nkind: feature\npatches:\n  - patch: p\n");
        Write("game.yml", "name: g\nuses:\n  - feature: f\n");
        var d = Assert.Single(Run("game.yml").Diagnostics);
        Assert.Contains("specially built Wine", d.Message);
        Assert.Contains("engine: eng", d.Hint);
        Assert.Empty(Run("features/f.yml").Diagnostics);
    }

    [Fact]
    public void Engine_must_exist_match_the_patch_base_and_offer_what_features_need()
    {
        Engine(provides: "[graphics]");
        Patch("wrong-base", baseId: "other-base");
        Write("features/needs.yml", "name: n\nkind: feature\nneeds_engine: [graphics, ray-tracing]\n");
        Write("features/p.yml", "name: p\nkind: feature\npatches:\n  - patch: wrong-base\n");
        Write("g1.yml", "name: g\nengine: engg\n");
        Write("g2.yml", "name: g\nengine: eng\nuses:\n  - feature: needs\n  - feature: p\n");
        Assert.Contains("no engine called 'engg'", Run("g1.yml").Diagnostics.Single().Message);
        Assert.Contains("did you mean", Run("g1.yml").Diagnostics.Single().Hint!, StringComparison.OrdinalIgnoreCase);

        var d = Run("g2.yml").Diagnostics;
        Assert.Contains(d, x => x.Message.Contains("needs a Wine that can 'ray-tracing'"));
        Assert.DoesNotContain(d, x => x.Message.Contains("'graphics'"));
        Assert.Contains(d, x => x.Message.Contains("made for 'other-base'"));
    }

    [Fact]
    public void Patches_can_provide_what_features_need()
    {
        Engine();
        Patch("p", extra: "provides: [cool]");
        Write("features/f.yml", "name: f\nkind: feature\nneeds_engine: [cool]\npatches:\n  - patch: p\n");
        Write("game.yml", "name: g\nengine: eng\nuses:\n  - feature: f\n");
        Assert.Empty(Run("game.yml").Diagnostics);
    }

    [Fact]
    public void Conflicting_features_are_reported()
    {
        Write("features/a.yml", "name: a\nkind: feature\nconflicts: [b]\n");
        Write("features/b.yml", "name: b\nkind: feature\n");
        Write("game.yml", "name: g\nuses:\n  - feature: a\n  - feature: b\n");
        Assert.Contains("'a' can't be used together with 'b'", Run("game.yml").Diagnostics.Single().Message);
    }

    [Fact]
    public void Fingerprint_changes_with_patches_and_engine_but_not_with_runtime_only_features()
    {
        Engine();
        Patch("p");
        Write("features/patched.yml", "name: p\nkind: feature\npatches:\n  - patch: p\n");
        Write("features/plain.yml", "name: q\nkind: feature\nenvironment:\n  X: \"1\"\n");
        Write("a.yml", "name: a\nengine: eng\nuses:\n  - feature: patched\n");
        Write("b.yml", "name: b\nengine: eng\nuses:\n  - feature: patched\n  - feature: plain\n");
        var a = Run("a.yml").EngineFingerprint;
        Assert.NotNull(a);
        Assert.Equal(a, Run("b.yml").EngineFingerprint);                                      // runtime-only feature: same engine
        Assert.Equal(a, Run("a.yml").EngineFingerprint);                                      // stable

        Patch("p", sha: Sha2);
        var changedPatch = Run("a.yml").EngineFingerprint;
        Assert.NotEqual(a, changedPatch);                                                     // patch content changed

        Engine();
        Write("engines/eng.yml", File.ReadAllText(Path.Combine(_root, "engines/eng.yml")).Replace("./configure", "./configure --x"));
        Assert.NotEqual(changedPatch, Run("a.yml").EngineFingerprint);                        // build step changed
    }

    [Fact]
    public void Patch_and_engine_files_are_checked_when_opened_on_their_own()
    {
        Write("patches/bad.yml", "name: bad\nkind: patch\nsource:\n  url: https://x\n  sha256: nothex\n");
        var d = Run("patches/bad.yml").Diagnostics.Select(x => x.Message).ToList();
        Assert.Contains(d, m => m.Contains("doesn't say which Wine"));
        Assert.Contains(d, m => m.Contains("needs its sha256"));
        Write("engines/bad.yml", "name: bad\nkind: engine\nbase:\n  url: https://x\n");
        var e = Run("engines/bad.yml").Diagnostics.Select(x => x.Message).ToList();
        Assert.Contains(e, m => m.Contains("needs a base id"));
        Assert.Contains(e, m => m.Contains("isn't pinned"));
    }

    [Fact]
    public void Download_step_must_be_complete_and_pinned()
    {
        Write("a.yml", "name: a\nsetup:\n  - download:\n      url: https://x/y.exe\n      as: y.exe\n  - download: oops\n");
        var d = Run("a.yml").Diagnostics;
        Assert.Contains(d, x => x.Severity == Severity.Warning && x.Message.Contains("isn't pinned"));
        Assert.Contains(d, x => x.Message.Contains("needs url, sha256 and as"));
    }
}

public class DownloadStepTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-steps").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Resolver_collects_download_steps_including_those_from_features()
    {
        var recipes = Path.Combine(_dir, "recipes");
        Directory.CreateDirectory(Path.Combine(recipes, "features"));
        File.WriteAllText(Path.Combine(recipes, "features", "f.yml"), $"name: f\nkind: feature\nsetup:\n  - download:\n      url: https://x/a.exe\n      sha256: {new string('a', 64)}\n      as: a.exe\n");
        var main = Path.Combine(recipes, "g.yml");
        File.WriteAllText(main, $"name: g\nuses:\n  - feature: f\nsetup:\n  - download:\n      url: https://x/b.exe\n      sha256: {new string('b', 64)}\n      as: b.exe\n");
        var r = new RecipeResolver(recipes).Resolve(File.ReadAllText(main), main);
        Assert.Empty(r.Diagnostics);
        Assert.Equal(new[] { "a.exe", "b.exe" }, r.Downloads.Select(d => d.As));
        Assert.Equal("https://x/b.exe", r.Downloads[1].Url);
    }

    [Fact]
    public void Download_names_must_be_plain_file_names()
    {
        var main = Path.Combine(_dir, "g.yml");
        File.WriteAllText(main, $"name: g\nsetup:\n  - download:\n      url: https://x/b.exe\n      sha256: {new string('b', 64)}\n      as: ../../etc/evil\n");
        var r = new RecipeResolver(_dir).Resolve(File.ReadAllText(main), main);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("plain file name"));
        Assert.Empty(r.Downloads);
    }

    [Fact]
    public async Task Fetch_downloads_and_checks_each_file()
    {
        var src = Path.Combine(_dir, "installer.exe");
        File.WriteAllText(src, "pretend installer");
        var sha = Gamey.Core.Util.Hashing.Sha256File(src);
        var home = Path.Combine(_dir, "home");

        var got = await Gamey.Core.Bottles.SetupDownloads.FetchAsync(home, [new DownloadStep { Url = new Uri(src).AbsoluteUri, Sha256 = sha, As = "Setup.exe" }]);
        Assert.Equal(Path.Combine(home, "downloads", "Setup.exe"), Assert.Single(got).Path);
        Assert.Equal("pretend installer", File.ReadAllText(got[0].Path));

        var ex = await Assert.ThrowsAsync<Gamey.Core.Util.DownloadException>(() =>
            Gamey.Core.Bottles.SetupDownloads.FetchAsync(Path.Combine(_dir, "home2"), [new DownloadStep { Url = new Uri(src).AbsoluteUri, Sha256 = new string('0', 64), As = "Setup.exe" }]));
        Assert.Contains("replaced the file", ex.Message);
    }

    [Fact]
    public void Battlenet_sample_downloads_the_pinned_installer()
    {
        var root = TestPaths.RecipesRoot();
        var file = Path.Combine(root, "overwatch-battlenet.yml");
        var d = Assert.Single(new RecipeResolver(root).Resolve(File.ReadAllText(file), file).Downloads);
        Assert.Equal("https://downloader.battle.net/download/installer/win/1.0.69/Battle.net-Setup.exe", d.Url);
        Assert.Equal("f4643a2086c0cecb1ab68cc601bf38c1a0a6f7ef5914ad03375cc9449385bec6", d.Sha256);
        Assert.Equal("Battle.net-Setup.exe", d.As);
    }
}
