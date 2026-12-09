using Gamey.Core.Bottles;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

public class ProgramDirectoryTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-cwd").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void A_program_on_C_starts_in_its_own_folder()
    {
        var layout = new BottleLayout(_dir);
        var game = Path.Combine(layout.DriveC, "Program Files (x86)", "TmNationsForever");
        Directory.CreateDirectory(game);
        Assert.Equal(game, BottleService.ProgramDirectory(layout, @"C:\Program Files (x86)\TmNationsForever\TmForever.exe"));
        Assert.Equal(game, BottleService.ProgramDirectory(layout, @"c:\Program Files (x86)\TmNationsForever\TmForeverLauncher.exe"));
    }

    [Theory]
    [InlineData(@"cmd")]                                   // a name, not a path
    [InlineData(@"Z:\Volumes\Mac\game.exe")]               // not drive C
    [InlineData(@"C:\game.exe")]                           // directly in C:\ – nothing to gain
    [InlineData(@"C:\Missing Folder\game.exe")]            // folder isn't there
    [InlineData(@"C:\Program Files\..\..\game.exe")]       // no climbing out
    public void Everything_else_keeps_the_default(string program)
    {
        var layout = new BottleLayout(_dir);
        Directory.CreateDirectory(Path.Combine(layout.DriveC, "Program Files"));
        Assert.Null(BottleService.ProgramDirectory(layout, program));
    }
}
