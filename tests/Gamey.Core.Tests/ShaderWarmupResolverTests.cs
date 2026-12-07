using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>`shader_warmup:` in a game recipe.</summary>
public class ShaderWarmupResolverTests
{
    private static readonly string Root = TestPaths.RecipesRoot();

    private const string Good = """
        shader_warmup:
          extractor: animestudio
          game: ArknightsEndfield
          data: Endfield_Data/StreamingAssets/VFS
          blocks:
            - 0CE8FA57
          version:
            - Endfield_Data/StreamingAssets/VFS/*.blc
            - config.ini
          jobs: 6
          tiers:
            - learned
        """;

    private static ResolveResult Resolve(string block) =>
        new RecipeResolver(Root).Resolve($"name: Other\nkind: recipe\nengine: cx-wine-26.3\ngame_program: Game.exe\n{block}\n", Path.Combine(Root, "warmup-test.yml"));

    [Fact]
    public void A_complete_block_becomes_a_typed_spec_that_reaches_the_bottle_settings()
    {
        var r = Resolve(Good);
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        var w = r.ShaderWarmup!;
        Assert.Equal("ArknightsEndfield", w.Game);
        Assert.Equal("Endfield_Data/StreamingAssets/VFS", w.Data);
        Assert.Equal(["0CE8FA57"], w.Blocks);
        Assert.Equal(["Endfield_Data/StreamingAssets/VFS/*.blc", "config.ini"], w.Version);
        Assert.Equal(6, w.Jobs);
        Assert.Equal(["learned"], w.Tiers);
        var settings = BottleSettings.From(r);
        Assert.Equal("Game.exe", settings.GameProgram);
        Assert.Equal("ArknightsEndfield", settings.ShaderWarmup!.Game);
    }

    [Fact]
    public void Blocks_jobs_and_tiers_have_defaults_and_a_game_without_the_block_has_none()
    {
        var r = Resolve("shader_warmup:\n  game: G\n  data: Data/VFS\n  version:\n    - config.ini");
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        Assert.Empty(r.ShaderWarmup!.Blocks);
        Assert.Equal(8, r.ShaderWarmup.Jobs);
        Assert.Equal(["learned", "common"], r.ShaderWarmup.Tiers);
        Assert.Null(Resolve("").ShaderWarmup);
    }

    [Theory]
    [InlineData("shader_warmup:\n  game: G\n  data: Data\n  version:\n    - a\n  jobs: 40", "jobs must be a number from 1 to 16")]
    [InlineData("shader_warmup:\n  game: G\n  data: ../outside\n  version:\n    - a", "relative to the game's install")]
    [InlineData("shader_warmup:\n  game: G\n  data: /abs\n  version:\n    - a", "relative to the game's install")]
    [InlineData("shader_warmup:\n  data: Data\n  version:\n    - a", "needs 'game'")]
    [InlineData("shader_warmup:\n  game: G\n  data: Data", "needs 'version'")]
    [InlineData("shader_warmup:\n  game: G\n  data: Data\n  version:\n    - ../../etc/passwd", "must stay inside the game's folder")]
    [InlineData("shader_warmup:\n  game: G\n  data: Data\n  version:\n    - a\n  tiers:\n    - everything", "'everything' is not a tier")]
    [InlineData("shader_warmup:\n  game: G\n  data: Data\n  version:\n    - a\n  blocks:\n    - ../x", "not a block name")]
    [InlineData("shader_warmup:\n  extractor: other\n  game: G\n  data: Data\n  version:\n    - a", "Only 'animestudio'")]
    [InlineData("shader_warmup: yes", "must be a block of settings")]
    public void Mistakes_are_named_in_plain_words(string block, string expected)
    {
        var r = Resolve(block);
        Assert.True(r.HasErrors);
        Assert.Contains(r.Diagnostics, d => d.ToString()!.Contains(expected));
        Assert.Null(r.ShaderWarmup);
    }

    [Fact]
    public void A_typo_in_the_block_gets_a_hint()
    {
        var r = Resolve("shader_warmup:\n  game: G\n  data: Data\n  version:\n    - a\n  job: 4");
        Assert.Contains(r.Diagnostics, d => d.ToString()!.Contains("Did you mean 'jobs'"));
    }

    [Fact]
    public void Endfield_gets_the_block_from_its_base_recipe_and_teaches_the_shim_where_to_write()
    {
        foreach (var name in new[] { "endfield-gryphlink.yml", "endfield-steam.yml" })
        {
            var file = Path.Combine(Root, name);
            var r = new RecipeResolver(Root).Resolve(File.ReadAllText(file), file);
            Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
            Assert.Equal("ArknightsEndfield", r.ShaderWarmup!.Game);
            Assert.Equal("Endfield.exe", r.GameProgram);
            Assert.Equal("{bottle}/warmup/record", r.Get("environment.GAMEY_PSO_RECORD_DIR"));
        }
    }
}

/// <summary>The 'learned' tier needs nothing from the game's files, so the feature alone works for any DirectX 11 game.</summary>
public class LearnedWarmupTests
{
    private static readonly string Root = TestPaths.RecipesRoot();

    private static ResolveResult Resolve(string body) =>
        new RecipeResolver(Root).Resolve($"name: Other\nkind: recipe\nengine: cx-wine-26.3\ngame_program: Game.exe\n{body}\n", Path.Combine(Root, "warmup-test.yml"));

    [Fact]
    public void The_feature_alone_warms_up_what_play_recorded()
    {
        var r = Resolve("uses:\n  - feature: shader-warmup");
        Assert.False(r.HasErrors, string.Join("\n", r.Diagnostics));
        Assert.Equal(["learned"], r.ShaderWarmup!.Tiers);
        Assert.Equal("{bottle}/warmup/record", r.Get("environment.GAMEY_PSO_RECORD_DIR"));
    }

    [Fact]
    public void A_learned_only_block_needs_no_extractor_data_or_version()
    {
        var r = Resolve("uses:\n  - feature: shader-warmup\nshader_warmup:\n  jobs: 4\n  tiers:\n    - learned");
        Assert.Empty(r.Diagnostics);
        Assert.Equal(4, r.ShaderWarmup!.Jobs);
        Assert.True(Resolve("uses:\n  - feature: shader-warmup\nshader_warmup:\n  tiers:\n    - common").HasErrors);   // common reads the assets
    }

    [Fact]
    public void A_block_without_the_feature_says_nothing_gets_recorded()
    {
        var r = Resolve("shader_warmup:\n  tiers:\n    - learned");
        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains("shader-warmup feature isn't used"));
    }
}
