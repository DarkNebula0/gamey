using System.Text.RegularExpressions;
using Gamey.Cli.Commands;
using Gamey.Cli.Help;
using Gamey.Core.Bottles;
using Gamey.Core.Games;

namespace Gamey.Cli.Tests;

public class HelpTests : CliTestBase
{
    private static string Source => Path.Combine(RepoRoot, "src", "Gamey.Cli");
    private static string RepoRoot
    {
        get { var d = AppContext.BaseDirectory; while (!File.Exists(Path.Combine(d, "Gamey.slnx"))) d = Path.GetDirectoryName(d)!; return d; }
    }

    /// <summary>The way a shell splits a line, as far as the examples need it.</summary>
    private static string[] Split(string line) => Regex.Matches(line, "\"([^\"]*)\"|(\\S+)").Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value).ToArray();

    [Theory]
    [InlineData]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("-h")]
    public async Task The_first_page_is_short_and_says_how_to_begin(params string[] args)
    {
        var page = (await Ok(args)).Out;
        Assert.Contains("gamey install overwatch", page);
        Assert.Contains("gamey help all", page);
        Assert.InRange(page.Split('\n').Length, 10, 30);
    }

    [Fact]
    public async Task The_full_list_has_every_command_and_fits_a_terminal()
    {
        var all = (await Ok("help", "all")).Out;
        Assert.All(HelpCatalog.All, e => Assert.Contains($"  gamey {e.Name} ", all));
        Assert.All(all.Split('\n'), l => Assert.InRange(l.Length, 0, 100));
        Assert.Equal(HelpCatalog.All.Length, HelpCatalog.All.Select(e => e.Name).Distinct().Count());
    }

    [Fact]
    public async Task Every_command_has_a_page_with_an_example_of_itself()
    {
        foreach (var e in HelpCatalog.All)
        {
            var page = (await Ok(["help", .. e.Words])).Out;
            Assert.StartsWith($"gamey {e.Name} – ", page);
            Assert.All(page.Split('\n'), l => Assert.InRange(l.Length, 0, 100));
            Assert.Equal(page, (await Ok([.. e.Words, "--help"])).Out);
            Assert.NotEmpty(e.Examples);
            Assert.All(e.Examples, x => Assert.Same(e, HelpText.Find(Split(x)[1..])));
            Assert.All(e.Examples.SelectMany(x => Split(x)).Where(w => e.Name != "run" && w.StartsWith("--")), o => Assert.Contains(e.Options, k => k.Option.StartsWith(o)));
        }
    }

    [Fact]
    public void Every_option_the_code_reads_is_described()
    {
        var described = HelpCatalog.All.SelectMany(e => e.Options).Select(o => o.Option.Split(' ')[0]).ToHashSet();
        var read = Directory.GetFiles(Source, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "(?:Opt|OptOrNull|Has|All|Number)\\(\"(--[a-z-]+)\"").Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(read.Count > 30);
        Assert.Empty(read.Except(described));
        Assert.Empty(described.Except(read).Except(["--env", "--debug", "--try"]));   // read by hand in `gamey run`
    }

    [Fact]
    public void Every_command_the_code_knows_is_described()
    {
        var code = File.ReadAllText(Path.Combine(Source, "Cli.cs"));
        var known = Regex.Matches(code, "case \\(\"([a-z-]+)\", (?:\"([a-z]+)\"(?: or \"([a-z]+)\")?|_|\\{)")
            .SelectMany(m => m.Groups[2].Success ? m.Groups.Values.Skip(2).Where(g => g.Success).Select(g => $"{m.Groups[1].Value} {g.Value}") : [m.Groups[1].Value]).ToList();
        foreach (var (file, word) in new[] { ("BottleCommands", "bottle"), ("EngineCommands", "engine"), ("PatchCommands", "patch"), ("WarmupCommands", "warmup") })
            known.AddRange(Regex.Matches(File.ReadAllText(Path.Combine(Source, "Commands", file + ".cs")), "^            case \"([a-z]+)\"", RegexOptions.Multiline).Select(m => $"{word} {m.Groups[1].Value}"));
        Assert.True(known.Count > 40);
        Assert.All(known, k => Assert.NotNull(HelpText.For(k.Split(' '))));
    }

    [Theory]
    [InlineData("stop --all --help")]
    [InlineData("stop g -h")]
    [InlineData("start g --help")]
    [InlineData("bottle delete g --yes --help")]
    [InlineData("bottle recreate g --help")]
    [InlineData("ps --kill --help")]
    [InlineData("run --env A=1 --help")]
    public async Task Asking_for_help_never_runs_the_command(string line)
    {
        await Bottle();
        Processes.Add(new WineProcInfo(new WineProc(12, 1, "05:00", 1, 1, "S", @"C:\x.exe"), "g", true, "left"));
        Assert.Contains("Usage", (await Ok(line.Split(' '))).Out);
        Assert.Empty(Wine.Commands);
        Assert.Empty(Killed);
        Assert.Single(Service().List());
    }

    [Fact]
    public async Task Help_meant_for_the_program_reaches_the_program()
    {
        await Bottle();
        await Ok("run", "g", "tool.exe", "--help");
        Assert.Equal(["tool.exe", "--help"], Wine.Commands[^1].Args);
        await Ok("start", "g", "--args", "--help");
        Assert.Contains("--help", Wine.Commands[^1].Args);
    }

    [Theory]
    [InlineData("strat g", "gamey start ")]
    [InlineData("instal overwatch", "gamey install ")]
    [InlineData("play g", "gamey start ")]
    [InlineData("uninstall g", "gamey bottle delete ")]
    [InlineData("update", "gamey recipe update ")]
    [InlineData("refresh g", "gamey bottle refresh ")]
    [InlineData("bottle crate g", "gamey bottle create ")]
    [InlineData("bottle feature ad", "gamey bottle feature ")]
    [InlineData("recipe inspekt x", "gamey recipe inspect ")]
    [InlineData("engine biuld", "gamey engine build ")]
    [InlineData("warmup stauts g", "gamey warmup status ")]
    [InlineData("home shwo", "gamey home show ")]
    [InlineData("help strat", "gamey start ")]
    public async Task A_typo_gets_a_suggestion(string line, string suggestion)
    {
        var r = await Gamey(line.Split(' '));
        Assert.Equal(2, r.Exit);
        Assert.Contains("There is no command", r.Error);
        Assert.Contains($"Did you mean  {suggestion}", r.Error);
        Assert.Empty(r.Out);
    }

    [Theory]
    [InlineData("xyzzy")]
    [InlineData("engine xyzzy cx-wine-26.3")]
    [InlineData("--json")]
    public async Task Nonsense_gets_no_wild_guess(string line)
    {
        var r = await Gamey(line.Split(' '));
        Assert.Equal(2, r.Exit);
        Assert.Contains("There is no command", r.Error);
        Assert.DoesNotContain("Did you mean", r.Error);
    }

    [Theory]
    [InlineData("bottle", "gamey bottle create")]
    [InlineData("bottle feature", "gamey bottle feature add")]
    [InlineData("bottle debug", "on|off")]
    [InlineData("steam stpo", "gamey steam stop")]
    [InlineData("recipe", "gamey recipe inspect")]
    [InlineData("engine", "gamey engine build")]
    [InlineData("patch", "gamey patch check")]
    [InlineData("runtime", "gamey runtime get")]
    [InlineData("test", "gamey test run")]
    [InlineData("warmup", "gamey warmup status")]
    [InlineData("schema", "gamey schema export")]
    [InlineData("debug", "gamey debug list")]
    public async Task Half_a_command_shows_what_it_can_be(string line, string shows)
    {
        var r = await Gamey(line.Split(' '));
        Assert.Equal(2, r.Exit);
        Assert.Contains(shows, r.Out);
        Assert.Equal(r.Out, (await Ok(["help", .. line.Split(' ')])).Out);   // the same page
    }

    [Fact]
    public async Task A_missing_or_wrong_bottle_name_lists_the_bottles()
    {
        await Fails("There are no bottles yet; make one with  gamey install <game>", "start");
        await Bottle("My Game");
        var r = await Fails("Missing bottle name. Your bottles: my-game", "start");
        Assert.Contains("gamey start <bottle> [program] [options]", r.Error);
        Assert.True(r.Error.Split('\n').Length < 12);                         // not the whole list any more
        await Fails("Your bottles: my-game", "start", "mygame");
    }

    [Fact]
    public async Task A_missing_bottle_name_without_the_drive_is_still_that_message()
    {
        Environment.SetEnvironmentVariable("GAMEY_HOME", "/Volumes/NoSuchDrive/Gamey");
        await Fails("Missing bottle name.", "start");
    }

    [Theory]
    [InlineData(BottleStatus.NeedsEngine, "engine build --bottle")]
    [InlineData(BottleStatus.NeedsWine, "bottle init")]
    [InlineData(BottleStatus.NeedsRuntime, "bottle init")]
    [InlineData(BottleStatus.Failed, "bottle init")]
    [InlineData(BottleStatus.Ready, "gamey start g")]
    public async Task Every_state_of_a_bottle_names_a_next_step_that_exists(string status, string step)
    {
        await Bottle();
        var b = Service().Get("g");
        b.Config.Settings.Engine = "cx-wine-26.3";
        b.Config.Status = status;
        var lines = NextStep.For(Service(), Recipes, b);
        Assert.Contains(lines, l => l.Contains(step));
        var commands = lines.SelectMany(l => Regex.Matches(l, @"gamey .*$").Select(m => m.Value)).ToList();
        Assert.All(commands, x => Assert.NotNull(HelpText.Find(Split(x)[1..])));
    }

    [Fact]
    public async Task Install_and_show_end_with_the_next_step()
    {
        var game = GameDefinition.LoadAll(Recipes).First(g => g.Id == "overwatch");
        var made = (await Gamey("install", game.Id, "--via", "Steam")).Out;
        var next = NextStep.For(Service(), Recipes, Service().Get("overwatch-2-steam"));
        Assert.EndsWith(string.Join('\n', next) + "\n", made);
        Assert.Contains(string.Join('\n', next), (await Ok("bottle", "show", "overwatch-2-steam")).Out);
        await Bottle();
        Assert.Contains("gamey start g", (await Ok("bottle", "init", "g")).Out);
        Assert.Contains("gamey install <game>", (await Ok("games")).Out);
    }

    [Fact]
    public void Every_gamey_line_in_the_readme_is_a_real_command()
    {
        var lines = File.ReadAllLines(Path.Combine(RepoRoot, "README.md")).Where(l => l.StartsWith("gamey ")).ToList();
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.NotNull(HelpText.Find(Split(l.Split('#')[0])[1..])));
    }
}
