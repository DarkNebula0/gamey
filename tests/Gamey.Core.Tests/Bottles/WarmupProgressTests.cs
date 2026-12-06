using Gamey.Core.Bottles;

namespace Gamey.Core.Tests.Bottles;

public class WarmupProgressTests
{
    [Fact]
    public void The_bar_only_moves_forward_through_reading_planning_and_compiling()
    {
        var steps = new[]
        {
            new WarmupProgress("check", 0, 1), new WarmupProgress("extract", 0, 2), new WarmupProgress("extract", 1, 2), new WarmupProgress("plan", 0, 1),
            new WarmupProgress("helper", 0, 6), new WarmupProgress("compile", 0, 6), new WarmupProgress("compile", 3, 6), new WarmupProgress("compile", 6, 6),
        };
        var fractions = steps.Select(s => s.Fraction).ToArray();
        Assert.Equal(fractions.Order().ToArray(), fractions);
        Assert.Equal(0, fractions[0]);
        Assert.Equal(1.0, fractions[^1], 3);
        Assert.All(fractions, f => Assert.InRange(f, 0, 1));
    }

    [Fact]
    public void Only_real_work_opens_the_panel_and_odd_numbers_are_kept_in_range()
    {
        Assert.False(new WarmupProgress("check", 0, 1).IsWork);
        Assert.False(new WarmupProgress("done", 1, 1).IsWork);
        Assert.All(new[] { "extract", "plan", "helper", "compile" }, s => Assert.True(new WarmupProgress(s, 0, 1).IsWork));
        Assert.InRange(new WarmupProgress("compile", 9, 6).Fraction, 0, 1);      // more done than total
        Assert.InRange(new WarmupProgress("compile", 0, 0).Fraction, 0, 1);      // nothing to do
    }
}
