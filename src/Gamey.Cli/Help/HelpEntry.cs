namespace Gamey.Cli.Help;

/// <summary>One command as the help shows it.</summary>
/// <param name="Name">The words that name it: "bottle create".</param>
/// <param name="Arguments">What comes after the name.</param>
/// <param name="Summary">One short line for the lists.</param>
internal sealed record HelpEntry(string Name, string Arguments, string Summary)
{
    /// <summary>More about it, for `gamey help &lt;command&gt;`; lines are printed as they are.</summary>
    public string Details { get; init; } = "";
    public (string Option, string Meaning)[] Options { get; init; } = [];
    /// <summary>Complete command lines to copy.</summary>
    public required string[] Examples { get; init; }

    public string[] Words => Name.Split(' ');
    public string Group => Words[0];
}

/// <summary>Commands under one heading of the full list.</summary>
internal sealed record HelpSection(string Title, HelpEntry[] Entries);
