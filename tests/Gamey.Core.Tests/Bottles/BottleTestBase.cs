using Gamey.Core.Bottles;

namespace Gamey.Core.Tests.Bottles;

public abstract class BottleTestBase : IDisposable
{
    protected readonly string Home = Directory.CreateTempSubdirectory("gamey-home").FullName;
    protected readonly string Recipes = Directory.CreateTempSubdirectory("gamey-recipes").FullName;
    protected readonly FakeWineRunner Wine = new();
    protected string FakeWineProgram = "";

    protected BottleTestBase()
    {
        // A copy of the real sample recipes, so tests can edit them freely.
        CopyDir(TestPaths.RecipesRoot(), Recipes);
        FakeWineProgram = Path.Combine(Home, "fake-wine");
        File.WriteAllText(FakeWineProgram, "");
        ImportRuntime("d3dmetal", "4.0-beta4");   // the sample recipes use Metal; tests that want "not imported yet" call RemoveRuntime
    }

    /// <summary>Marks a bring-your-own runtime as imported (the files themselves aren't needed by the fake Wine).</summary>
    protected void ImportRuntime(string name, string version)
    {
        var dir = new Gamey.Core.Engines.RuntimeStore(Home).DirFor(name, version);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "runtime.yml"), $"name: {name}\nversion: \"{version}\"\n");
        // what Apple's runtime looks like inside the store (enough for the engine copy and the system32 step)
        foreach (var rel in new[] { "lib/wine/x86_64-windows/d3d11.dll", "lib/external/libd3dshared.dylib" })
        {
            var p = Path.Combine(dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, "apple's");
        }
    }

    protected void RemoveRuntime(string name, string version) =>
        Directory.Delete(new Gamey.Core.Engines.RuntimeStore(Home).DirFor(name, version), true);

    public void Dispose()
    {
        Directory.Delete(Home, true);
        Directory.Delete(Recipes, true);
    }

    /// <summary>A service whose locator finds the fake Wine (or nothing).</summary>
    protected BottleService Service(bool wineAvailable = true, IWineRunner? runner = null) =>
        new(Home, Recipes, runner ?? Wine,
            new WineLocator(Home, key => key == "GAMEY_WINE" && wineAvailable ? FakeWineProgram : null),
            () => new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));

    protected string WriteRecipe(string id, string yaml)
    {
        var p = Path.Combine(Recipes, id + ".yml");
        File.WriteAllText(p, yaml);
        return p;
    }

    protected static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }
}
