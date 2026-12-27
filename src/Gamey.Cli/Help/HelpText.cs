using System.Text;

namespace Gamey.Cli.Help;

/// <summary>Finds the help for what was typed and lays it out: the start page, one command, a group, the full list, "did you mean".</summary>
internal static class HelpText
{
    public const string Start = """
        Gamey runs Windows games on your Mac.

        Getting started
          gamey games               see which games Gamey knows
          gamey install overwatch   set one of them up; it tells you what to do next
          gamey bottle list         see what you have set up
          gamey start <bottle>      play
          gamey stop <bottle>       close it again, also when it hangs

        A bottle is a separate little Windows for one game.
        Where you see <…>, type your own word in its place, without the < >.

        If something doesn't work
          gamey bottle show <bottle>   the state of a bottle, and what to do next
          gamey home show              where Gamey keeps everything, and whether that drive is fine

        More help
          gamey help <command>      one command with examples, e.g.  gamey help install
          gamey help all            every command
        """;

    /// <summary>Other words people try.</summary>
    private static readonly Dictionary<string, string> Synonyms = new()
    {
        ["play"] = "start", ["launch"] = "start", ["open"] = "start", ["quit"] = "stop", ["close"] = "stop", ["kill"] = "stop", ["exit"] = "stop",
        ["add"] = "install", ["new"] = "install", ["remove"] = "bottle delete", ["uninstall"] = "bottle delete", ["rm"] = "bottle delete",
        ["ls"] = "bottle list", ["list"] = "bottle list", ["bottles"] = "bottle list", ["update"] = "recipe update", ["upgrade"] = "recipe update", ["recipes"] = "recipe status",
        ["build"] = "engine build", ["game"] = "games", ["processes"] = "ps", ["status"] = "bottle show", ["settings"] = "home show",
    };

    private static readonly Dictionary<string, string> GroupTitles = new()
    {
        ["steam"] = "the Steam all bottles share", ["bottle"] = "making, changing and deleting bottles", ["home"] = "where Gamey keeps everything",
        ["recipe"] = "how games are set up", ["engine"] = "the Wine that runs the games", ["runtime"] = "parts you download yourself",
        ["debug"] = "extra logging", ["test"] = "measurements and checks", ["warmup"] = "preparing a game's shaders", ["patch"] = "changes to Wine", ["schema"] = "the recipe format",
    };

    /// <summary>The command these arguments name: the longest one that fits ("bottle feature add" before "bottle").</summary>
    public static HelpEntry? Find(IReadOnlyList<string> args) =>
        HelpCatalog.All.Where(e => e.Words.Length <= args.Count && e.Words.SequenceEqual(args.Take(e.Words.Length))).MaxBy(e => e.Words.Length);

    public static HelpEntry[] GroupOf(string word) => HelpCatalog.All.Where(e => e.Group == word).ToArray();

    /// <summary>
    /// Whether --help or -h is meant for Gamey. In `gamey run` everything from the bottle on belongs to the program, and the
    /// value of an option (--args "--help") is never the question for help.
    /// </summary>
    public static bool Asked(IReadOnlyList<string> args)
    {
        if (args.Count > 0 && args[0] == "run")
        {
            var i = 1;
            while (i + 1 < args.Count && args[i] is "--env" or "--debug" or "--try") i += 2;
            return i < args.Count && IsHelp(args[i]);
        }
        return args.Where((a, i) => IsHelp(a) && !(i > 0 && args[i - 1] is "--args" or "--name" or "--note")).Any();
    }

    private static bool IsHelp(string a) => a is "--help" or "-h";

    /// <summary>The help for some words: a command, a group ("bottle"), or null when there is no such thing.</summary>
    public static string? For(IReadOnlyList<string> words)
    {
        if (words.Count == 0) return Start;
        if (words[0] == "all") return All();
        if (Find(words) is { } entry) return Command(entry);
        // "bottle", "bottle feature"; not "bottle nonsense"
        var under = HelpCatalog.All.Where(e => e.Words.Length > words.Count && e.Words.Take(words.Count).SequenceEqual(words)).ToArray();
        return under.Length > 0 ? Group(words, under) : null;
    }

    public static string All()
    {
        var b = new StringBuilder("Every Gamey command. For options and examples:  gamey help <command>\n");
        foreach (var s in HelpCatalog.Sections)
        {
            b.Append($"\n{s.Title}\n");
            foreach (var e in s.Entries) b.Append(Row("gamey " + e.Name, e.Summary, 29));
        }
        b.Append("\nWords\n");
        foreach (var (word, meaning) in HelpCatalog.Glossary) b.Append(Row(word, meaning, 29));
        b.Append("\nEnvironment variables\n");
        b.Append(Row("GAMEY_HOME", "the folder Gamey keeps everything in", 29));
        b.Append(Row("GAMEY_RECIPES", "the recipes folder to use", 29));
        b.Append(Row("GAMEY_WINE", "a Wine program to use instead of a built engine", 29));
        return b.ToString().TrimEnd();
    }

    public static string Command(HelpEntry e)
    {
        var b = new StringBuilder($"gamey {e.Name} – {e.Summary}\n\nUsage\n  {Line(e)}\n");
        if (e.Details.Length > 0) b.Append('\n').AppendJoin('\n', Wrap(e.Details, Width)).Append('\n');
        if (e.Options.Length > 0)
        {
            b.Append("\nOptions\n");
            foreach (var (option, meaning) in e.Options) b.Append(Row(option, meaning, 26));
        }
        b.Append(e.Examples.Length == 1 ? "\nExample\n" : "\nExamples\n");
        foreach (var x in e.Examples) b.Append($"  {x}\n");
        if (e.Words.Length == 1 && GroupOf(e.Group) is { Length: > 1 } more)
        {
            b.Append("\nSee also\n");
            foreach (var m in more.Where(m => m != e)) b.Append(Row("gamey " + m.Name, m.Summary, 26));
        }
        return b.ToString().TrimEnd();
    }

    private static string Group(IReadOnlyList<string> words, HelpEntry[] entries)
    {
        var name = string.Join(' ', words);
        var b = new StringBuilder($"gamey {name}{(GroupTitles.TryGetValue(name, out var t) ? " – " + t : "")}\n\n");
        foreach (var e in entries) b.Append(Row("gamey " + e.Name, e.Summary, 29));
        b.Append($"\nOptions and examples:  gamey help {entries[0].Name}");
        return b.ToString();
    }

    /// <summary>Under an error: how the command is written, and where to read more.</summary>
    public static string Reminder(IReadOnlyList<string> args) =>
        Find(args) is not { } e ? "See:  gamey help" : $"Write it like this:\n  {Line(e)}\nFor example:\n  {e.Examples[0]}\nMore:  gamey help {e.Name}";

    /// <summary>For something that isn't a command: what was probably meant.</summary>
    public static string Unknown(IReadOnlyList<string> args)
    {
        var group = GroupOf(args[0]);
        var typed = string.Join(' ', args.Take(group.Length > 0 ? 2 : 1));
        var b = new StringBuilder($"There is no command 'gamey {typed}'.");
        if (Suggest(args) is { } s) b.Append($" Did you mean  gamey {s}  ?");
        b.Append(group.Length > 0 ? $"\nSee what there is:  gamey help {args[0]}" : "\nSee what there is:  gamey help");
        return b.ToString();
    }

    public static string? Suggest(IReadOnlyList<string> args)
    {
        var word = args[0].ToLowerInvariant();
        if (GroupOf(word) is { Length: > 0 } group)
            return args.Count < 2 ? null : Closest(args[1].ToLowerInvariant(), group.Where(e => e.Words.Length > 1).Select(e => (e.Words[1], $"{word} {e.Words[1]}")));
        if (Synonyms.TryGetValue(word, out var same)) return same;
        if (Closest(word, HelpCatalog.All.Select(e => (e.Group, e.Group))) is { } near) return near;
        return HelpCatalog.All.FirstOrDefault(e => e.Words.Length > 1 && e.Words[^1] == word)?.Name;   // "refresh" → bottle refresh
    }

    private static string? Closest(string word, IEnumerable<(string Word, string Answer)> choices)
    {
        var best = choices.Select(c => (c.Answer, c.Word, Distance: Distance(word, c.Word))).MinBy(x => x.Distance);
        return best.Word is not null && best.Distance <= (word.Length <= 3 ? 1 : 2) && best.Distance < best.Word.Length ? best.Answer : null;
    }

    /// <summary>How many typing slips lie between two words: a letter wrong, missing, too many, or two swapped.</summary>
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
            {
                d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }

    private static string Line(HelpEntry e)
    {
        var line = $"gamey {e.Name} {e.Arguments}".TrimEnd();
        return e.Options.Any(o => !e.Arguments.Contains(o.Option.Split(' ')[0])) ? line + " [options]" : line;
    }

    private const int Width = 100;

    /// <summary>Two columns; what doesn't fit goes on in the right one.</summary>
    private static string Row(string left, string right, int width)
    {
        var lines = Wrap(right, Width - width - 3);
        var b = new StringBuilder(left.Length < width ? $"  {left.PadRight(width)} {lines[0]}\n" : $"  {left}\n");
        foreach (var l in left.Length < width ? lines.Skip(1) : lines) b.Append(' ', width + 3).Append(l).Append('\n');
        return b.ToString();
    }

    /// <summary>Breaks a text into lines at its spaces; its own line breaks stay.</summary>
    private static List<string> Wrap(string text, int width)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                if (line.Length > 0 && line.TrimEnd().Length + 1 + word.Length > width) { lines.Add(line.TrimEnd()); line = ""; }
                line = line.Length == 0 ? word : line + " " + word;
            }
            lines.Add(line.TrimEnd());
        }
        return lines;
    }
}
