namespace Gamey.Core.Recipes;

/// <summary>Where the recipes in use come from, which decides whether Gamey may update them.</summary>
public enum RecipeOrigin
{
    /// <summary>GAMEY_RECIPES points at a folder of the person's own: never touched.</summary>
    Environment,
    /// <summary>A developer checkout next to the program (the repository's recipes/): never touched.</summary>
    Checkout,
    /// <summary>Gamey's own copy in Application Support, fetched from the recipe repository. On a new Mac it isn't there yet.</summary>
    Managed,
    /// <summary>A plain folder in Application Support (older Gamey versions).</summary>
    Folder,
}

public sealed record RecipeRoot(string Path, RecipeOrigin Origin)
{
    /// <summary>Gamey keeps these up to date itself.</summary>
    public bool Updatable => Origin is RecipeOrigin.Managed or RecipeOrigin.Folder;
    /// <summary>The recipes were never fetched: Gamey.app comes without any.</summary>
    public bool Missing => Origin == RecipeOrigin.Managed && !Directory.Exists(Path);
}

/// <summary>Finds the recipes folder, the same way for the app and the command line.</summary>
public static class RecipeLocation
{
    public static string DataDir => System.Environment.GetEnvironmentVariable("GAMEY_SETTINGS_DIR") is { Length: > 0 } own ? own : System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "Gamey");

    /// <summary>Gamey's own copy of the recipe repository; the recipes are its recipes/ folder.</summary>
    public static string ManagedRepo => System.IO.Path.Combine(DataDir, "recipes-repo");

    public static RecipeRoot Find(string? baseDirectory = null, string? environment = null, string? dataDir = null)
    {
        environment ??= System.Environment.GetEnvironmentVariable("GAMEY_RECIPES");
        if (!string.IsNullOrEmpty(environment)) return new(environment, RecipeOrigin.Environment);

        baseDirectory ??= AppContext.BaseDirectory;
        // Gamey.app never takes a recipes folder it happens to lie next to (dist/ in this repository).
        var inApp = baseDirectory.Contains(".app/Contents/", StringComparison.Ordinal);
        if (!inApp)
            for (var d = new DirectoryInfo(baseDirectory); d != null; d = d.Parent)
            {
                var candidate = System.IO.Path.Combine(d.FullName, "recipes");
                // A real recipe folder, not just any folder called recipes (macOS ignores case: "Recipes/" matches too).
                if (Directory.Exists(System.IO.Path.Combine(candidate, "features")) || Directory.Exists(System.IO.Path.Combine(candidate, "games")))
                    return new(candidate, RecipeOrigin.Checkout);
            }

        var data = dataDir ?? DataDir;
        var managed = System.IO.Path.Combine(data, "recipes-repo", "recipes");
        var folder = System.IO.Path.Combine(data, "recipes");
        return !Directory.Exists(managed) && Directory.Exists(folder) ? new(folder, RecipeOrigin.Folder) : new(managed, RecipeOrigin.Managed);
    }
}
