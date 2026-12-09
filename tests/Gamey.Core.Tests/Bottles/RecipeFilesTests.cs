using Gamey.Core.Bottles;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

public class RecipeFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gamey-rf-" + Guid.NewGuid().ToString("N"));
    private BottleLayout Layout => new(_root);
    public RecipeFilesTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void Writes_inside_the_bottle_and_only_when_changed()
    {
        var s = new BottleSettings();
        s.Files["{prefix}/drive_c/a.conf"] = "x = 1\n";
        var first = RecipeFiles.Apply(Layout, s, "/e/bin/wine");
        Assert.Single(first);
        Assert.Equal("x = 1\n", File.ReadAllText(first[0]));
        Assert.Empty(RecipeFiles.Apply(Layout, s, "/e/bin/wine"));
        s.Files["{prefix}/drive_c/a.conf"] = "x = 2\n";
        Assert.Single(RecipeFiles.Apply(Layout, s, "/e/bin/wine"));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("{bottle}/../x")]
    [InlineData("{nope}/x")]
    public void Refuses_paths_outside_the_bottle(string path)
    {
        var s = new BottleSettings();
        s.Files[path] = "x";
        Assert.Throws<BottleException>(() => RecipeFiles.Apply(Layout, s, "/e/bin/wine"));
    }
}
