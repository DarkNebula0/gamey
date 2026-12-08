using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

public class WorkInProgressTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("false", null)]
    [InlineData("true", WorkInProgress.Default)]
    [InlineData("no fullscreen yet", "Work in progress: no fullscreen yet")]
    public void Value_becomes_a_warning_or_nothing(string? value, string? expected) =>
        Assert.Equal(expected, WorkInProgress.FromValue(value));

    [Fact]
    public void Read_finds_the_flag_in_a_recipe_file()
    {
        var f = Path.GetTempFileName();
        File.WriteAllText(f, "name: X\nkind: recipe\nwip: true\n");
        Assert.Equal(WorkInProgress.Default, WorkInProgress.Read(f));
        File.WriteAllText(f, "name: X\nkind: recipe\n");
        Assert.Null(WorkInProgress.Read(f));
        File.Delete(f);
    }
}
