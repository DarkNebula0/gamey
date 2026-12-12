using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

public class FixVersionTests
{
    [Theory]
    [InlineData("1", 1, 0)]
    [InlineData("1.2", 1, 2)]
    [InlineData(" 3.10 ", 3, 10)]
    public void Versions_are_major_minor_and_a_whole_number_is_major_dot_zero(string text, int major, int minor)
    {
        Assert.True(FixVersion.TryParse(text, out var v));
        Assert.Equal(new FixVersion(major, minor), v);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("1.2.3")]
    [InlineData("-1")]
    [InlineData("v1")]
    [InlineData("1.x")]
    public void Anything_else_is_not_a_version(string text) => Assert.False(FixVersion.TryParse(text, out _));

    [Fact]
    public void Versions_sort_by_major_then_minor() => Assert.True(new FixVersion(1, 10) > new FixVersion(1, 2) && new FixVersion(2, 0) > new FixVersion(1, 99));

    [Theory]
    [InlineData("^1", "1.0", true)]
    [InlineData("^1", "1.7", true)]
    [InlineData("^1", "2.0", false)]
    [InlineData("^1.2", "1.1", false)]
    [InlineData("^1.2", "1.3", true)]
    [InlineData("1.2", "1.2", true)]
    [InlineData("1.2", "1.3", false)]
    [InlineData("1", "1.0", true)]
    [InlineData("*", "9.9", true)]
    [InlineData("", "4.0", true)]
    public void A_range_allows_what_npm_would(string range, string version, bool allowed)
    {
        Assert.True(VersionRange.TryParse(range, out var r));
        Assert.True(FixVersion.TryParse(version, out var v));
        Assert.Equal(allowed, r.Allows(v));
    }

    [Theory]
    [InlineData("^")]
    [InlineData("~1.2")]
    [InlineData("^banana")]
    public void A_range_that_isnt_one_is_refused(string range) => Assert.False(VersionRange.TryParse(range, out _));
}
