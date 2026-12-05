namespace Gamey.Core.Recipes;

/// <summary>Where the recipes in use come from, which decides whether Gamey may update them.</summary>
public enum RecipeOrigin
{
    /// <summary>GAMEY_RECIPES points at a folder of the person's own: never touched.</summary>
    Environment,
    /// <summary>A developer checkout next to the program (the repository's recipes/): never touched.</summary>
    Checkout,
    /// <summary>Gamey's own git clone in Application Support: updated with "Update recipes".</summary>
    Managed,
    /// <summary>The snapshot inside Gamey.app (read-only), until Gamey has its own clone.</summary>
    Bundled,
    /// <summary>A plain folder in Application Support (older Gamey versions).</summary>
    Folder,
}

public sealed record RecipeRoot(string Path, RecipeOrigin Origin)
{
    /// <summary>Gamey keeps these up to date itself (its clone, or the app's snapshot until there is one).</summary>
    public bool Updatable => Origin is RecipeOrigin.Managed or RecipeOrigin.Bundled or RecipeOrigin.Folder;
}

/// <summary>Finds the recipes folder, the same way for the app and the command line.</summary>
public static class RecipeLocation
{
    public static string DataDir => System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "Gamey");

    /// <summary>Gamey's own git clone of the recipe repository; the recipes are its recipes/ folder.</summary>
    public static string ManagedRepo => System.IO.Path.Combine(DataDir, "recipes-repo");

    public static RecipeRoot Find(string? baseDirectory = null, string? environment = null, string? dataDir = null)
    {
        environment ??= System.Environment.GetEnvironmentVariable("GAMEY_RECIPES");
        if (!string.IsNullOrEmpty(environment)) return new(environment, RecipeOrigin.Environment);

        baseDirectory ??= AppContext.BaseDirectory;
        // Inside Gamey.app the program is Contents/MacOS/; the snapshot is Contents/Resources/recipes.
        var bundled = System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDirectory, "..", "Resources", "recipes"));
        var inApp = Directory.Exists(bundled) && baseDirectory.Contains(".app/Contents/", StringComparison.Ordinal);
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
        if (Directory.Exists(managed)) return new(managed, RecipeOrigin.Managed);
        if (inApp) return new(bundled, RecipeOrigin.Bundled);
        return new(System.IO.Path.Combine(data, "recipes"), RecipeOrigin.Folder);
    }
}
