namespace Gamey.Cli.Tests;

public class EnginePruneCommandTests : CliTestBase
{
    private string Engine()
    {
        var dir = Path.Combine(Home, "engines", "cx-aaaaaaaa");
        Directory.CreateDirectory(Path.Combine(dir, "bin"));
        File.WriteAllText(Path.Combine(dir, "bin", "wine"), "x");
        return dir;
    }

    [Fact]
    public async Task Asks_first_and_only_yes_deletes()
    {
        var dir = Engine();
        var stdin = Console.In;
        try
        {
            foreach (var answer in new[] { "n\n", "\n", "" })   // no, just Enter, nobody there to answer
            {
                Console.SetIn(new StringReader(answer));
                var r = await Gamey("engine", "prune");
                Assert.Equal(1, r.Exit);
                Assert.Contains("cx-aaaaaaaa", r.Out);
                Assert.Contains("nothing was changed", r.Out);
                Assert.True(Directory.Exists(dir));
            }
            Console.SetIn(new StringReader("y\n"));
            await Ok("engine", "prune");
            Assert.False(Directory.Exists(dir));
        }
        finally { Console.SetIn(stdin); }
    }

    [Fact]
    public async Task Yes_skips_the_question_and_an_empty_list_says_so()
    {
        var dir = Engine();
        Assert.DoesNotContain("[y/N]", (await Ok("engine", "prune", "--yes")).Out);
        Assert.False(Directory.Exists(dir));
        Assert.Contains("No unused engines", (await Ok("engine", "prune")).Out);
    }
}
