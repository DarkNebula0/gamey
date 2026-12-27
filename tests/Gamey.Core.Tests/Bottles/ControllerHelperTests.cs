using Gamey.Core.Bottles;

namespace Gamey.Core.Tests.Bottles;

public sealed class ControllerHelperTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gamey-controller-" + Guid.NewGuid().ToString("N"));
    private string UserHome => Path.Combine(_root, "home");
    private string Apps => Path.Combine(_root, "apps");
    private BottleLayout Layout => new(Path.Combine(_root, "bottle"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string FakeApp(string parent, string helper = "helper-v1")
    {
        var app = Path.Combine(parent, "Nokcandu.app");
        Directory.CreateDirectory(Path.Combine(app, "Contents", "Resources"));
        File.WriteAllText(ControllerHelper.HelperIn(app), helper);
        return app;
    }

    private static BottleSettings Settings(string? present = null)
    {
        var s = new BottleSettings();
        if (present is not null) s.Environment["GAMEY_CONTROLLER_PRESENT"] = present;
        return s;
    }

    [Fact]
    public void Missing_app_stops_the_start_with_install_instructions()
    {
        var ex = Assert.Throws<BottleException>(() => ControllerHelper.Prepare(Layout, Settings(), UserHome, Apps));
        Assert.Contains("brew install", ex.Message);
    }

    [Fact]
    public void Copies_the_helper_and_writes_a_minimal_profile()
    {
        FakeApp(Path.Combine(UserHome, "Applications"));
        Assert.Null(ControllerHelper.Prepare(Layout, Settings("ds4"), UserHome, Apps));
        var dir = ControllerHelper.StateDir(Layout);
        Assert.Equal("helper-v1", File.ReadAllText(Path.Combine(dir, ControllerHelper.HelperFile)));
        Assert.Equal("nokpad 1\npresent ds4\n", File.ReadAllText(Path.Combine(dir, "pad-map")));
    }

    [Fact]
    public void Defaults_to_xbox_and_prefers_the_users_applications_folder()
    {
        FakeApp(Apps, "system");
        FakeApp(Path.Combine(UserHome, "Applications"), "user");
        ControllerHelper.Prepare(Layout, Settings(), UserHome, Apps);
        var dir = ControllerHelper.StateDir(Layout);
        Assert.Equal("user", File.ReadAllText(Path.Combine(dir, ControllerHelper.HelperFile)));
        Assert.Contains("present xbox", File.ReadAllText(Path.Combine(dir, "pad-map")));
    }

    [Fact]
    public void A_profile_kept_as_pad_map_user_wins_and_a_new_helper_replaces_the_old()
    {
        var app = FakeApp(Apps);
        var dir = ControllerHelper.StateDir(Layout);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "pad-map.user"), "nokpad 1\npresent switchpro\nplayer 1 asis\n");
        ControllerHelper.Prepare(Layout, Settings("ds4"), UserHome, Apps);
        Assert.Contains("player 1 asis", File.ReadAllText(Path.Combine(dir, "pad-map")));
        File.WriteAllText(ControllerHelper.HelperIn(app), "helper-v2-longer");
        ControllerHelper.Prepare(Layout, Settings(), UserHome, Apps);
        Assert.Equal("helper-v2-longer", File.ReadAllText(Path.Combine(dir, ControllerHelper.HelperFile)));
    }

    [Fact]
    public void Clears_the_bottles_off_switch_and_warns_about_the_global_one()
    {
        FakeApp(Apps);
        var dir = ControllerHelper.StateDir(Layout);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "pad-driver-off"), "");
        var global = Path.Combine(UserHome, "Library", "Application Support", "Nokcandu");
        Directory.CreateDirectory(global);
        File.WriteAllText(Path.Combine(global, "controller-profiles-off"), "");
        var note = ControllerHelper.Prepare(Layout, Settings(), UserHome, Apps);
        Assert.False(File.Exists(Path.Combine(dir, "pad-driver-off")));
        Assert.Contains("switched off", note);
    }
}
