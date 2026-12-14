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
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("1.")]
    [InlineData(".1")]
    [InlineData("+1")]
    [InlineData("1.-1")]
    [InlineData("1 .2")]
    [InlineData("1,2")]
    [InlineData("^1")]
    [InlineData("*")]
    [InlineData("99999999999")]
    public void Anything_else_is_not_a_version(string? text) => Assert.False(FixVersion.TryParse(text, out _));

    [Fact]
    public void Versions_sort_by_major_then_minor() => Assert.True(new FixVersion(1, 10) > new FixVersion(1, 2) && new FixVersion(2, 0) > new FixVersion(1, 99));

    [Fact]
    public void A_list_of_versions_sorts_numerically()
    {
        var sorted = new[] { "1.10", "2", "1.2", "1", "1.9" }.Select(t => { FixVersion.TryParse(t, out var v); return v; }).Order().Select(v => v.ToString());
        Assert.Equal(["1.0", "1.2", "1.9", "1.10", "2.0"], sorted);
    }

    [Fact]
    public void Comparison_operators_agree_with_each_other()
    {
        FixVersion a = new(1, 2), same = new(1, 2), b = new(1, 3);
        Assert.True(a <= same && a >= same && !(a < same) && !(a > same) && a == same);
        Assert.True(a < b && a <= b && b > a && b >= a && a != b);
    }

    [Fact]
    public void A_whole_number_is_the_same_version_as_major_dot_zero()
    {
        FixVersion.TryParse("2", out var whole);
        FixVersion.TryParse("2.0", out var dotted);
        Assert.Equal(dotted, whole);
        Assert.Equal(new FixVersion(2, 0), (FixVersion)2);
        Assert.Equal("2.0", whole.ToString());
    }

    [Theory]
    [InlineData("1")]
    [InlineData("1.2")]
    [InlineData("3.10")]
    public void ToString_reads_back_as_the_same_version(string text)
    {
        FixVersion.TryParse(text, out var v);
        Assert.True(FixVersion.TryParse(v.ToString(), out var again));
        Assert.Equal(v, again);
    }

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
    [InlineData("^^1")]
    [InlineData("^0")]
    [InlineData(">=1")]
    [InlineData("1 - 2")]
    [InlineData("1 || 2")]
    [InlineData("1.x")]
    [InlineData("latest")]
    [InlineData("^1.2.3")]
    public void A_range_that_isnt_one_is_refused(string range) => Assert.False(VersionRange.TryParse(range, out _));

    [Theory]
    [InlineData("^1.2", "1.2", true)]     // the base itself
    [InlineData("^1.2", "1.10", true)]    // minor compares as a number
    [InlineData("^1.2", "2.2", false)]    // a newer major is never in a caret range
    [InlineData("^2", "1.9", false)]      // nor an older one
    [InlineData("^2", "2.0", true)]
    [InlineData("2", "2.1", false)]       // a bare major is exact: 2.0 only
    [InlineData("2.0", "2.0", true)]
    [InlineData(" ^1 ", "1.4", true)]     // spaces around are fine
    [InlineData(null, "1.0", true)]       // no version line: anything, the newest is taken
    [InlineData("   ", "7.3", true)]
    [InlineData(" * ", "1.0", true)]
    public void Range_edges(string? range, string version, bool allowed)
    {
        Assert.True(VersionRange.TryParse(range, out var r));
        Assert.True(FixVersion.TryParse(version, out var v));
        Assert.Equal(allowed, r.Allows(v));
    }

    [Theory]
    [InlineData("", "*")]
    [InlineData("*", "*")]
    [InlineData("^1", "^1.0")]
    [InlineData("^1.2", "^1.2")]
    [InlineData("1", "1.0")]
    [InlineData("1.2", "1.2")]
    public void A_range_is_shown_in_its_full_form_and_reads_back_the_same(string text, string shown)
    {
        Assert.True(VersionRange.TryParse(text, out var r));
        Assert.Equal(shown, r.ToString());
        Assert.True(VersionRange.TryParse(r.ToString(), out var again));
        Assert.Equal(r, again);
    }

    [Fact]
    public void A_refused_range_leaves_any()
    {
        Assert.False(VersionRange.TryParse("~1", out var r));
        Assert.Equal(VersionRange.Any, r);
    }
}
