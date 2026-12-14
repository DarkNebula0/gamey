using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>`processes:` – per-program overrides that become the WINE_WRAP_PROGRAM_* setting the engine patch reads.</summary>
public class ProcessesResolverTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gamey-processes").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private ResolveResult Resolve(string recipe, params (string rel, string text)[] files)
    {
        foreach (var (rel, text) in files)
        {
            var p = Path.Combine(_root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, text);
        }
        var path = Path.Combine(_root, "game.yml");
        File.WriteAllText(path, recipe);
        return new RecipeResolver(_root).Resolve(recipe, path);
    }

    [Fact]
    public void An_entry_becomes_one_wrap_setting_and_quotes_what_has_spaces()
    {
        var r = Resolve("""
            name: game
            processes:
              Game.exe:
                wrap: C:\tools\wrap.exe
                wrap_args:
                  - --close
                  - A.exe,B.exe
                  - --restart
                  - C:\Program Files\Launcher\launcher.exe
            """);

        Assert.Empty(r.Diagnostics);
        Assert.Equal(@"Game.exe=C:\tools\wrap.exe --close A.exe,B.exe --restart ""C:\Program Files\Launcher\launcher.exe""",
            r.Get("environment.WINE_WRAP_PROGRAM_GAME_EXE"));
    }

    [Fact]
    public void A_wrapper_path_with_spaces_is_quoted()
    {
        var r = Resolve("name: game\nprocesses:\n  Game.exe:\n    wrap: C:\\my tools\\wrap.exe\n");

        Assert.Equal(@"Game.exe=""C:\my tools\wrap.exe""", r.Get("environment.WINE_WRAP_PROGRAM_GAME_EXE"));
    }

    [Fact]
    public void Game_program_works_as_the_name_and_a_recipe_overrides_a_feature_by_the_same_name()
    {
        var feature = "name: wrapper\nkind: feature\nprocesses:\n  \"{game_program}\":\n    wrap: C:\\feature.exe\n";
        var r = Resolve("name: game\ngame_program: Game.exe\nuses:\n  - feature: wrapper\nprocesses:\n  \"{game_program}\":\n    wrap: C:\\recipe.exe\n",
            ("features/wrapper.yml", feature));

        Assert.Empty(r.Diagnostics);
        Assert.Equal(@"Game.exe=C:\recipe.exe", r.Get("environment.WINE_WRAP_PROGRAM_GAME_PROGRAM"));
    }

    [Theory]
    [InlineData("processes:\n  notaprogram:\n    wrap: C:\\w.exe\n", "not a program file name")]
    [InlineData("processes:\n  Game.exe:\n    wrap: w.exe\n", "full Windows path")]
    [InlineData("processes:\n  Game.exe:\n    wrap_args: [--x]\n", "full Windows path")]
    [InlineData("processes:\n  Game.exe:\n    wrap: C:\\w.exe\n    wrap_args: [\"a;b\"]\n", "can't contain")]
    [InlineData("processes:\n  Game.exe:\n    run: C:\\w.exe\n", "not understood")]
    [InlineData("processes:\n  - Game.exe\n", "must map")]
    public void Bad_entries_are_errors(string body, string message)
    {
        var r = Resolve("name: game\n" + body);

        Assert.Contains(r.Diagnostics, d => d.Severity == Severity.Error && d.Message.Contains(message));
        Assert.Null(r.Get("environment.WINE_WRAP_PROGRAM_GAME_EXE"));
    }
}
