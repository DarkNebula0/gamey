using Gamey.Core.Games;
using Xunit;

namespace Gamey.Core.Tests;

public class GameSearchTests
{
    private static readonly GameDefinition Overwatch = new()
    {
        Id = "overwatch", Name = "Overwatch 2", Description = "Blizzard's team shooter.",
        Installs = [new GameInstall { Name = "Battle.net", Recipe = "overwatch-battlenet" }, new GameInstall { Name = "Steam", Recipe = "overwatch-steam" }],
    };

    [Theory]
    [InlineData("", true)]
    [InlineData("overwatch", true)]
    [InlineData("OVERWATCH steam", true)]
    [InlineData("battle.net", true)]
    [InlineData("blizzard shooter", true)]
    [InlineData("Ovérwatch", true)]
    [InlineData("overwatch epic", false)]
    [InlineData("diablo", false)]
    public void Every_word_must_appear_somewhere_in_the_game(string query, bool matches) =>
        Assert.Equal(matches, GameSearch.Matches(Overwatch, query));
}
