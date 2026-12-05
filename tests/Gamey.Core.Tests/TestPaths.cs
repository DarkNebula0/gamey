namespace Gamey.Core.Tests;

internal static class TestPaths
{
    public static string RecipesRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "recipes", "features"))) return Path.Combine(d.FullName, "recipes");
        throw new DirectoryNotFoundException("recipes folder not found");
    }
}
