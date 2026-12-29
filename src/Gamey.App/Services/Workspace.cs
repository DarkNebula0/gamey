using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Gamey.Core.Storage;

namespace Gamey.App.Services;

/// <summary>What every screen works with: the storage folder, the recipes in use and the bottle service made from both.</summary>
public sealed class Workspace
{
    private readonly Func<string, string, BottleService> _make;

    public SettingsStore Settings { get; }
    public AppMemory Memory { get; }
    public string Home { get; private set; }
    public string RecipesRoot { get; private set; }
    public BottleService Service { get; private set; }

    /// <summary>Where the recipes are looked for and what fetches them; tests put their own in.</summary>
    public Func<RecipeRoot> FindRecipes { get; init; } = () => RecipeLocation.Find();
    public Func<RecipeUpdater> MakeUpdater { get; init; } = () => new RecipeUpdater();

    /// <summary>The storage folder or the recipes folder is another one now.</summary>
    public event Action? Moved;
    /// <summary>Bottles were made, changed or deleted.</summary>
    public event Action? Changed;

    public Workspace(string recipesRoot, SettingsStore? settings = null, Func<string, string, BottleService>? make = null)
    {
        Settings = settings ?? new SettingsStore();
        Memory = AppMemory.Load(Settings.Directory);
        _make = make ?? ((home, root) => new BottleService(home, root, new ProcessWineRunner()));
        RecipesRoot = recipesRoot;
        Home = StorageLocation.Resolve(Settings);
        Service = _make(Home, RecipesRoot);
    }

    public bool NeedsStorageChoice => StorageLocation.NeedsChoice(Settings);

    /// <summary>The name of the drive the storage folder is on; null for this Mac's own.</summary>
    public string? DriveName => DriveOf(Home);

    public static string? DriveOf(string path) => path.StartsWith("/Volumes/", StringComparison.Ordinal) ? path["/Volumes/".Length..].Split('/')[0] : null;

    /// <summary>The storage folder is on a drive that isn't connected. Asks macOS, so not for the UI thread.</summary>
    public bool IsDriveMissing()
    {
        if (DriveName is not { } name) return false;
        var mount = "/Volumes/" + name;
        return !Directory.Exists(mount) || !StorageLocation.IsMountPoint(mount);
    }

    /// <summary>Checks a folder, remembers it and works there from now on. Throws BottleException when it can't be used.</summary>
    public async Task SetHomeAsync(string path)
    {
        var home = await Task.Run(() => StorageLocation.EnsureUsable(path));
        var s = Settings.Load();
        s.Home = home;
        Settings.Save(s);
        Home = home;
        Service = _make(Home, RecipesRoot);
        Moved?.Invoke();
    }

    public void SetRecipesRoot(string root)
    {
        if (root == RecipesRoot) return;
        RecipesRoot = root;
        Service = _make(Home, RecipesRoot);
        Moved?.Invoke();
    }

    public void RaiseChanged() => Changed?.Invoke();
}
