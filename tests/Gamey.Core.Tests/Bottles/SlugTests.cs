using Gamey.Core.Bottles;

namespace Gamey.Core.Tests.Bottles;

public class SlugTests : BottleTestBase
{
    [Theory]
    [InlineData("  My Game: 2nd Edition! ", "my-game-2nd-edition")]
    [InlineData("a--b__c", "a-b-c")]
    [InlineData("Ünïcode", "n-code")]
    [InlineData("../../etc", "etc")]
    [InlineData("!!!", "")]
    [InlineData("a2345678901234567890123456789012345678 bcd", "a2345678901234567890123456789012345678-b")]
    [InlineData("a23456789012345678901234567890123456789 bcd", "a23456789012345678901234567890123456789")]   // no dash left at the cut
    public void A_name_becomes_a_safe_folder_name(string name, string slug) => Assert.Equal(slug, BottleService.Slugify(name));

    [Fact]
    public async Task Names_that_leave_nothing_or_are_taken_are_refused()
    {
        WriteRecipe("bare", "name: Bare\n");
        await Assert.ThrowsAsync<BottleException>(() => Service().CreateAsync("!!!", "bare"));
        await Service().CreateAsync("My Game", "bare");
        await Assert.ThrowsAsync<BottleException>(() => Service().CreateAsync("my game", "bare"));
        Assert.Throws<BottleException>(() => Service().Get("../my-game"));
    }
}
