using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>
/// The shipped samples are the documentation – they must always be clean. "Changed since it was tested" is the one
/// exception: it says a setup needs play-testing, not that a file is wrong, and `gamey recipe status` lists it.
/// </summary>
public class SampleRecipeTests
{
    private static string RecipesRoot() => TestPaths.RecipesRoot();

    public static IEnumerable<object[]> Files() =>
        Directory.EnumerateFiles(RecipesRoot(), "*.yml", SearchOption.AllDirectories).Select(f => new object[] { f });

    [Theory]
    [MemberData(nameof(Files))]
    public void Sample_has_no_diagnostics(string file)
    {
        var r = new RecipeResolver(RecipesRoot()).Resolve(File.ReadAllText(file), file);
        var problems = r.Diagnostics.Where(d => !(d.Severity == Severity.Warning && d.Message.StartsWith(RecipeResolver.LockWarningStart))).ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems.Select(d => $"{d.Line}: {d.Message}")));
    }

    [Fact]
    public void Steam_recipe_composes_features_into_settings_engine_and_patches()
    {
        var root = RecipesRoot();
        var file = Path.Combine(root, "overwatch-steam.yml");
        var r = new RecipeResolver(root).Resolve(File.ReadAllText(file), file);

        Assert.Equal("1", r.Get("environment.MTL_HUD_ENABLED"));                    // metal [hud]
        Assert.Equal("d3dmetal", r.Get("environment.CX_GRAPHICS_BACKEND"));          // metal
        Assert.Equal("Overwatch.exe", r.Get("environment.WINEMAC_MOUSELOOK"));       // raw-mouse
        Assert.Equal(@"C:\Program Files (x86)\Steam\steam.exe", r.Get("launch.program"));
        Assert.Equal("cx-wine-26.3", r.Engine);
        Assert.Equal(new[] { "wine-kernelbase-append-game-arguments", "wine-dbghelp-dwarf-div", "wine-v1-canvas", "wine-mouselook", "wine-ntdll-syscall-log", "wine-server-registry-save", "wine-portable-directory-boolean", "wine-msttsengine-macos", "wine-sapi-voice-status", "wine-winemac-command-q" }, r.Patches.Select(p => p.Name));
        Assert.True(r.Patches.Single(p => p.Name == "wine-v1-canvas").AddedAsDependency);   // canvas comes in because mouselook comes after it
        Assert.NotNull(r.EngineFingerprint);
        Assert.Equal("d3dmetal", Assert.Single(r.Runtimes).Name);
    }

    [Fact]
    public void Battlenet_recipe_adds_its_own_features_on_top()
    {
        var root = RecipesRoot();
        var file = Path.Combine(root, "overwatch-battlenet.yml");
        var r = new RecipeResolver(root).Resolve(File.ReadAllText(file), file);

        Assert.Contains("wine-win32u-display-log", r.Patches.Select(p => p.Name));
        Assert.Equal("Y", r.Get("registry[HKCU\\Software\\Wine\\Mac Driver].RetinaMode"));
        Assert.Equal(6, r.Effective.Single(e => e.Path == "launch.arguments").Values.Count);
        Assert.Equal("--exec=launch Pro", r.Effective.Single(e => e.Path == "launch.arguments").Last.Text);
        // steam and battlenet need the same engine only if they ask for the same patches
        var steam = new RecipeResolver(root).Resolve(File.ReadAllText(Path.Combine(root, "overwatch-steam.yml")), Path.Combine(root, "overwatch-steam.yml"));
        Assert.NotEqual(steam.EngineFingerprint, r.EngineFingerprint);
    }

    [Fact]
    public void The_sdl_engine_is_the_plain_one_plus_sdl()
    {
        // one file is a copy of the other: a fix to one has to reach the other
        string[] Lines(string engine) => File.ReadAllLines(Path.Combine(RecipesRoot(), "engines", engine + ".yml"))
            .SkipWhile(l => !l.StartsWith("author:")).ToArray();
        var plain = Lines("cx-wine-26.3");
        var sdl = Lines("cx-wine-26.3-sdl").ToList();
        var start = sdl.FindIndex(l => l.StartsWith("  - name: sdl2"));
        var end = sdl.FindIndex(start + 1, l => l.StartsWith("  - name: "));
        sdl.RemoveRange(start, end - start);
        Assert.Equal(plain, sdl.Where(l => !l.Contains("--with-sdl") && !l.Contains("SDL2_CFLAGS") && !l.Contains("SDL2_LIBS") && !l.Contains("SONAME_LIBSDL2"))
            .Select(l => l.Replace("|SDL2)|HAVE_SDL_H\"", ")\"")));
    }

    [Fact]
    public void Dmc5_keeps_the_d3dmetal_shim_when_a_bottle_switches_the_controller_on()
    {
        var file = Path.Combine(RecipesRoot(), "dmc5-steam.yml");
        var resolver = new RecipeResolver(RecipesRoot());
        Assert.Equal("{native:d3dm-pso-shim}", resolver.Resolve(File.ReadAllText(file), file).Get("environment.DYLD_INSERT_LIBRARIES"));

        var r = resolver.Resolve(File.ReadAllText(file), file, [new FeatureUse { Name = "controller", Options = ["ds4"] }]);
        Assert.False(r.HasErrors);
        const string both = "{native:d3dm-pso-shim}:{bottle}/nokcandu/nokcandu-rawmouse.dylib";
        var s = Gamey.Core.Bottles.BottleSettings.From(r);
        Assert.Equal(both, s.Environment["DYLD_INSERT_LIBRARIES"]);
        Assert.Equal(both, s.Registry[@"HKCU\Environment"]["DYLD_INSERT_LIBRARIES"].Data);
        Assert.Contains("wine-controller-emulation", r.Patches.Select(p => p.Name));
    }
}

public class TemplateTests
{
    [Theory]
    [InlineData("My Cool Game!", "my-cool-game")]
    [InlineData("  ", "new-recipe")]
    [InlineData("Overwatch 2 (Steam)", "overwatch-2-steam")]
    public void File_names_are_friendly(string title, string expected) => Assert.Equal(expected, RecipeTemplates.FileNameFor(title));

    [Fact]
    public void New_recipe_template_has_no_errors()
    {
        var dir = Directory.CreateTempSubdirectory("gamey").FullName;
        try
        {
            var file = Path.Combine(dir, "x.yml");
            var text = RecipeTemplates.NewRecipe("My game");
            File.WriteAllText(file, text);
            var r = new RecipeResolver(dir).Resolve(text, file);
            Assert.Empty(r.Diagnostics);
        }
        finally { Directory.Delete(dir, true); }
    }
}
