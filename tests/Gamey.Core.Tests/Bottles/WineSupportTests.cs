using Gamey.Core.Bottles;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

public class DllOverridesTests
{
    [Theory]
    [InlineData("native", "n")]
    [InlineData("builtin", "b")]
    [InlineData("native then builtin", "n,b")]
    [InlineData("builtin then native", "b,n")]
    [InlineData("disabled", "")]
    [InlineData("  Native Then Builtin ", "n,b")]
    public void Words_map_to_wine_codes(string word, string code) => Assert.Equal(code, DllOverrides.Code(word));

    [Fact]
    public void Unknown_word_is_an_error() => Assert.Throws<ArgumentException>(() => DllOverrides.Code("yes"));

    [Fact]
    public void Map_is_sorted_and_joined() =>
        Assert.Equal("d3d12=n,b;dxgi=n;winmm=", DllOverrides.ToWineString(new Dictionary<string, string>
        { ["winmm"] = "disabled", ["dxgi"] = "native", ["d3d12"] = "native then builtin" }));
}

public class WineLocatorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-loc").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private string Touch(string rel)
    {
        var p = Path.Combine(_dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, "");
        return p;
    }

    [Fact]
    public void Order_is_recipe_then_env_then_store_then_path()
    {
        var fromRecipe = Touch("recipe/wine");
        var fromEnv = Touch("env/wine");
        var stored = Touch("home/runtimes/wine/11/bin/wine");
        var onPath = Touch("bin/wine64");
        var home = Path.Combine(_dir, "home");
        var env = new Dictionary<string, string> { ["GAMEY_WINE"] = fromEnv, ["PATH"] = Path.Combine(_dir, "bin") };
        string? Env(string k) => env.GetValueOrDefault(k);

        Assert.Equal(fromRecipe, new WineLocator(home, Env).Locate(fromRecipe, "11"));
        Assert.Equal(fromEnv, new WineLocator(home, Env).Locate(null, "11"));
        env.Remove("GAMEY_WINE");
        Assert.Equal(stored, new WineLocator(home, Env).Locate(null, "11"));
        Assert.Equal(onPath, new WineLocator(home, Env).Locate(null, "other-version"));
        env.Remove("PATH");
        Assert.Null(new WineLocator(home, Env).Locate(null, "other-version"));
    }

    [Fact]
    public void With_an_engine_required_only_overrides_and_the_built_engine_count()
    {
        var onPath = Touch("bin/wine");
        var engine = Touch("engine/bin/wine");
        var stored = Touch("home/runtimes/wine/11/bin/wine");
        var env = new Dictionary<string, string> { ["PATH"] = Path.Combine(_dir, "bin") };
        var loc = new WineLocator(Path.Combine(_dir, "home"), k => env.GetValueOrDefault(k));

        Assert.Equal(engine, loc.Locate(null, "11", engine, requireEngine: true));
        Assert.Null(loc.Locate(null, "11", Path.Combine(_dir, "not-built/bin/wine"), requireEngine: true));   // PATH and store are ignored
        env["GAMEY_WINE"] = onPath;
        Assert.Equal(onPath, loc.Locate(null, "11", null, requireEngine: true));                              // an explicit override still wins
        Assert.Equal(stored, new WineLocator(Path.Combine(_dir, "home"), _ => null).Locate(null, "11"));
    }

    [Fact]
    public void Placeholders_expand_only_what_they_know()
    {
        var layout = new BottleLayout("/b/x");
        Assert.Equal("/e/lib:/usr/lib", Placeholders.Expand("{engine}/lib:/usr/lib", layout, "/e/bin/wine"));
        Assert.Equal("{engine}/lib", Placeholders.Expand("{engine}/lib", layout, "/somewhere/wine"));      // not in a bin folder: unchanged
        Assert.Equal("/b/x/prefix|/b/x/mods|/b/x", Placeholders.Expand("{prefix}|{mods}|{bottle}", layout, "/e/bin/wine"));
        Assert.Equal("{unknown}", Placeholders.Expand("{unknown}", layout, "/e/bin/wine"));
    }

    [Fact]
    public void A_recipe_program_that_does_not_exist_is_skipped() =>
        Assert.Null(new WineLocator(_dir, _ => null).Locate(Path.Combine(_dir, "missing"), null));
}

/// <summary>Runs the real process runner against a stand-in "wine" shell script.</summary>
public class ProcessWineRunnerTests : BottleTestBase
{
    [Fact]
    public async Task Real_process_path_initializes_a_bottle()
    {
        var script = Path.Combine(Home, "wine");
        File.WriteAllText(script, """
            #!/bin/sh
            mkdir -p "$WINEPREFIX/drive_c"
            touch "$WINEPREFIX/system.reg"
            echo "$@ arch=$WINEARCH overrides=$WINEDLLOVERRIDES" >> "$WINEPREFIX/../calls.txt"
            echo "hello from fake wine"
            """);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var svc = new BottleService(Home, Recipes, new ProcessWineRunner(TimeSpan.FromSeconds(30)),
            new WineLocator(Home, k => k == "GAMEY_WINE" ? script : null));
        var bottle = await svc.CreateAsync("real", "overwatch-steam");

        Assert.Equal(BottleStatus.Ready, bottle.Status);
        var calls = File.ReadAllLines(Path.Combine(bottle.Layout.Root, "calls.txt"));
        Assert.Equal("wineboot --init arch=win64 overrides=mscoree,mshtml=", calls[0]);
        Assert.Equal("winecfg -v win10 arch=win64 overrides=mscoree,mshtml=", calls[1]);
        Assert.Contains("hello from fake wine", File.ReadAllText(bottle.Layout.InitLog));
    }

    [Fact]
    public async Task Missing_program_is_reported_not_thrown()
    {
        var r = await new ProcessWineRunner().RunAsync(
            new WineCommand("/definitely/not/wine", ["x"], new Dictionary<string, string>(), Home));
        Assert.Equal(-1, r.ExitCode);
        Assert.Contains("Could not start", r.Output);
    }
}

public class WineEnvironmentTests
{
    [Fact]
    public void Windows_only_variables_of_the_Mac_do_not_reach_Wine()
    {
        // Claude Code's shell sets this; inside Wine it hid the 7z.exe the Petit Planet installer had just unpacked.
        var psi = new System.Diagnostics.ProcessStartInfo("/usr/bin/true");
        psi.Environment["NoDefaultCurrentDirectoryInExePath"] = "1";
        psi.Environment["HOME"] = "/Users/someone";

        ProcessWineRunner.ApplyEnvironment(psi, new Dictionary<string, string> { ["WINEPREFIX"] = "/p" });

        Assert.False(psi.Environment.ContainsKey("NoDefaultCurrentDirectoryInExePath"));
        Assert.Equal("/Users/someone", psi.Environment["HOME"]);
        Assert.Equal("/p", psi.Environment["WINEPREFIX"]);
    }

    [Fact]
    public void A_bottle_can_still_set_it_on_purpose()
    {
        var psi = new System.Diagnostics.ProcessStartInfo("/usr/bin/true");
        ProcessWineRunner.ApplyEnvironment(psi, new Dictionary<string, string> { ["NoDefaultCurrentDirectoryInExePath"] = "1" });
        Assert.Equal("1", psi.Environment["NoDefaultCurrentDirectoryInExePath"]);
    }
}
