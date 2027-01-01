using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Tests.Bottles;

#pragma warning disable CA1416 // Unix file modes: Gamey runs on macOS

namespace Gamey.Core.Tests.Engines;

public class EnginePrunerTests : BottleTestBase
{
    private string Engines => Path.Combine(Home, "engines");
    private static string Fingerprint(char c) => new string(c, 8) + new string('0', 56);

    private void Engine(string folder)
    {
        Directory.CreateDirectory(Path.Combine(Engines, folder, "bin"));
        File.WriteAllText(Path.Combine(Engines, folder, "bin", "wine"), "0123456789");
    }

    private void UseBottle(string slug, string? fingerprint = null, string? wineProgram = null)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Home, "bottles", slug)).FullName;
        var config = new BottleConfig { Name = slug, Slug = slug };
        config.Settings.Engine = fingerprint is null ? null : "cx";
        config.Settings.EngineFingerprint = fingerprint;
        BottleYaml.Write(Path.Combine(dir, "bottle.yml"), config, "");
        BottleYaml.Write(Path.Combine(dir, "bottle.lock.yml"), new BottleLock { WineProgram = wineProgram }, "");
    }

    private IEnumerable<string> Unused() => new EnginePruner(Service()).FindUnused().Select(e => Path.GetFileName(e.Dir));

    [Fact]
    public void Keeps_what_a_bottle_asks_for_with_its_runtime_copies()
    {
        foreach (var f in new[] { "cx-aaaaaaaa", "cx-aaaaaaaa+d3d-1", "cx-bbbbbbbb", "cx-bbbbbbbb+d3d-1" }) Engine(f);
        UseBottle("one", fingerprint: Fingerprint('a'));
        Assert.Equal(["cx-bbbbbbbb", "cx-bbbbbbbb+d3d-1"], Unused());
    }

    [Fact]
    public void Keeps_what_the_lock_started_with_even_under_an_old_path()
    {
        Engine("cx-aaaaaaaa");
        Engine("cx-aaaaaaaa+d3d-1");
        UseBottle("one", wineProgram: "/old place/engines/cx-aaaaaaaa+d3d-1/bin/wine");
        Assert.Empty(Unused());
    }

    [Theory]
    [InlineData("bottle.yml")]
    [InlineData("bottle.lock.yml")]
    public void An_unreadable_bottle_stops_everything(string file)
    {
        Engine("cx-aaaaaaaa");
        UseBottle("one");
        File.WriteAllText(Path.Combine(Home, "bottles", "one", file), ": [ not yaml");
        var ex = Assert.Throws<BottleException>(() => new EnginePruner(Service()).FindUnused());
        Assert.Contains("one", ex.Message);
    }

    [Fact]
    public void A_running_build_stops_everything()
    {
        Engine("cx-aaaaaaaa");
        var work = Directory.CreateDirectory(Path.Combine(BuildFolder.For(Home), "work", "cx"));
        using var held = new FileStream(Path.Combine(work.FullName, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Assert.Throws<BottleException>(() => new EnginePruner(Service()).FindUnused());
    }

    [Fact]
    public void Leaves_other_folders_and_links_alone()
    {
        Engine("cx-aaaaaaaa.building");
        Engine("cx-aaaaaaaa+d3d-1.building");
        Engine("my-own-wine");
        var outside = Directory.CreateDirectory(Path.Combine(Home, "outside"));
        Directory.CreateSymbolicLink(Path.Combine(Engines, "cx-cccccccc"), outside.FullName);
        Assert.Empty(Unused());
    }

    [Fact]
    public void Delete_looks_again_first()
    {
        Engine("cx-aaaaaaaa");
        Engine("cx-bbbbbbbb");
        var pruner = new EnginePruner(Service());
        var listed = pruner.FindUnused();
        Assert.All(listed, e => Assert.Equal(10, e.Bytes));
        UseBottle("late", fingerprint: Fingerprint('a'));
        Assert.Equal("cx-bbbbbbbb", Path.GetFileName(Assert.Single(pruner.Delete(listed)).Dir));
        Assert.True(Directory.Exists(Path.Combine(Engines, "cx-aaaaaaaa")));
        Assert.False(Directory.Exists(Path.Combine(Engines, "cx-bbbbbbbb")));
    }

    private void Refused() => Assert.Throws<BottleException>(() => new EnginePruner(Service()).FindUnused());

    [Theory]
    [InlineData("bottle.yml")]
    [InlineData("bottle.lock.yml")]
    public void An_empty_bottle_file_stops_everything(string file)
    {
        Engine("cx-aaaaaaaa");
        UseBottle("one");
        File.WriteAllText(Path.Combine(Home, "bottles", "one", file), "");
        Refused();
    }

    [Fact]
    public void A_lock_without_its_bottle_file_stops_everything()
    {
        Engine("cx-aaaaaaaa");
        UseBottle("one");
        File.Delete(Path.Combine(Home, "bottles", "one", "bottle.yml"));
        Refused();
    }

    [Fact]
    public void A_bottle_folder_that_cannot_be_opened_stops_everything()
    {
        Engine("cx-aaaaaaaa");
        UseBottle("one");
        var dir = Path.Combine(Home, "bottles", "one");
        File.SetUnixFileMode(dir, UnixFileMode.None);
        try { Refused(); }
        finally { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Theory]
    [InlineData("bottles/elsewhere")]
    [InlineData("bottles")]
    public void A_link_to_a_drive_that_is_not_there_stops_everything(string link)
    {
        Engine("cx-aaaaaaaa");
        if (link.Contains('/')) Directory.CreateDirectory(Path.Combine(Home, "bottles"));
        Directory.CreateSymbolicLink(Path.Combine(Home, link), Path.Combine(Home, "unplugged"));
        Refused();
    }

    [Fact]
    public void Keeps_the_engine_a_running_process_comes_from()
    {
        Engine("cx-aaaaaaaa+d3d-1");
        Engine("cx-aaaaaaaa");
        var pruner = new EnginePruner(Service(), () => ["/private/somewhere/engines/cx-aaaaaaaa+d3d-1/bin/wineserver"]);
        Assert.Empty(pruner.FindUnused());
    }

    [Fact]
    public void Keeps_the_engine_GAMEY_WINE_points_into()
    {
        Engine("cx-aaaaaaaa");
        var pruner = new EnginePruner(Service(), gameyWine: Path.Combine(Engines, "cx-aaaaaaaa", "bin", "wine"));
        Assert.Empty(pruner.FindUnused());
    }

    [Fact]
    public void What_an_interrupted_delete_left_goes_even_if_the_engine_is_used()
    {
        Engine("cx-aaaaaaaa.deleting");
        Engine("cx-aaaaaaaa+d3d-1.deleting");
        UseBottle("one", fingerprint: Fingerprint('a'));
        var pruner = new EnginePruner(Service());
        Assert.Equal(2, pruner.Delete(pruner.FindUnused()).Count);
        Assert.Empty(Directory.GetDirectories(Engines));
    }

    [Fact]
    public void A_delete_that_fails_leaves_nothing_that_counts_as_built()
    {
        Engine("cx-aaaaaaaa");
        var bin = Path.Combine(Engines, "cx-aaaaaaaa", "bin");
        File.SetUnixFileMode(bin, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var pruner = new EnginePruner(Service());
        var moved = Path.Combine(Engines, "cx-aaaaaaaa.deleting", "bin");
        try
        {
            Assert.ThrowsAny<Exception>(() => pruner.Delete(pruner.FindUnused()));
            Assert.False(Directory.Exists(Path.Combine(Engines, "cx-aaaaaaaa")));
        }
        finally { File.SetUnixFileMode(Directory.Exists(moved) ? moved : bin, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Fact]
    public void No_build_can_start_while_deleting()
    {
        Engine("cx-aaaaaaaa");
        var lockFile = Path.Combine(Directory.CreateDirectory(Path.Combine(BuildFolder.For(Home), "work", "cx")).FullName, ".lock");
        File.WriteAllText(lockFile, "");
        var free = new List<bool>();
        var pruner = new EnginePruner(Service(), () =>
        {
            try { using var s = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None); free.Add(true); }
            catch (IOException) { free.Add(false); }
            return [];
        });
        pruner.Delete(pruner.FindUnused());
        Assert.NotEmpty(free);
        Assert.DoesNotContain(true, free);
    }
}
