using Avalonia.Threading;
using Gamey.App.Services;
using Gamey.App.ViewModels;
using Gamey.Core.Bottles;
using Gamey.Core.Storage;
using Gamey.Core.Tests.Bottles;

namespace Gamey.App.Tests;

/// <summary>An empty Gamey folder with a stand-in for Wine, and the app's state on top of it.</summary>
public abstract class AppTestBase : BottleTestBase
{
    protected readonly string Settings = Directory.CreateTempSubdirectory("gamey-settings").FullName;

    protected SettingsStore Store(string? home)
    {
        var store = new SettingsStore(Settings);
        if (home is not null) { var s = store.Load(); s.Home = home; store.Save(s); }
        return store;
    }

    protected ShellViewModel Shell(string? home = null, bool wine = true) => new(new Workspace(Recipes, Store(home ?? Home),
        (h, root) => new BottleService(h, root, Wine, new WineLocator(h, key => key == "GAMEY_WINE" && wine ? FakeWineProgram : null))));

    protected void SignIntoSteam()
    {
        var steam = SharedSteam.Dir(Home);
        Directory.CreateDirectory(Path.Combine(steam, "config"));
        File.WriteAllText(Path.Combine(steam, "steam.exe"), "");
        File.WriteAllText(Path.Combine(steam, "config", "loginusers.vdf"), "\"users\" { \"76561190000000000\" { } }");
    }

    protected void Download(string appId, string name, long size)
    {
        var apps = Directory.CreateDirectory(Path.Combine(SharedSteam.Dir(Home), "steamapps")).FullName;
        File.WriteAllText(Path.Combine(apps, $"appmanifest_{appId}.acf"), $"\"appid\" \"{appId}\"\n\"name\" \"{name}\"\n\"StateFlags\" \"4\"\n\"installdir\" \"{name}\"\n\"SizeOnDisk\" \"{size}\"\n");
        Directory.CreateDirectory(Path.Combine(apps, "common", name));
    }

    protected static async Task Until(Func<bool> done, Func<string>? state = null)
    {
        for (var i = 0; i < 600 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
        Assert.True(done(), $"It didn't happen within 12 seconds. {state?.Invoke()}");
    }

    protected static GameItem Game(ShellViewModel shell, string id) => shell.All.Single(g => g.Id == id);

    /// <summary>With nothing installed on the test machine the setup would step in; these tests are about what comes after it.</summary>
    protected static void OpenPage(ShellViewModel shell, string id) => shell.OpenGame(Game(shell, id));
}
