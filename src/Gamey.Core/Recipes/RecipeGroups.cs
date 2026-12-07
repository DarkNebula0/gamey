namespace Gamey.Core.Recipes;

/// <summary>How the Recipes list is sectioned: games first, then setups, then the building blocks they are made of.</summary>
public static class RecipeGroups
{
    /// <summary>Kinds in the order they are listed. "recipe" are the setups (files directly in the recipes folder).</summary>
    public static readonly string[] Order = [KeyHints.Game, KeyHints.Recipe, KeyHints.Feature, KeyHints.Engine, KeyHints.Patch, KeyHints.Runtime, KeyHints.Test, KeyHints.Lock];

    public static string Title(string kind) => kind switch
    {
        KeyHints.Game => "Games",
        KeyHints.Recipe => "Setups",
        KeyHints.Feature => "Features – building blocks",
        KeyHints.Engine => "Engines – building blocks",
        KeyHints.Patch => "Patches – building blocks",
        KeyHints.Runtime => "Runtimes – building blocks",
        KeyHints.Test => "Tests",
        KeyHints.Lock => "Locks – what each setup was tested with",
        _ => kind,
    };

    /// <summary>One line telling a newcomer what the section is.</summary>
    public static string Explain(string kind) => kind switch
    {
        KeyHints.Game => "What you install and play.",
        KeyHints.Recipe => "How a game's bottle is made. Games point at these.",
        KeyHints.Feature => "Ready-made behaviours a setup can use (Metal graphics, raw mouse…).",
        KeyHints.Engine => "The Wine a setup runs on, built from source.",
        KeyHints.Patch => "Changes to Wine's source that features need.",
        KeyHints.Runtime => "Graphics components such as D3DMetal.",
        KeyHints.Test => "Measurements that show a feature really helps.",
        KeyHints.Lock => "Written by gamey recipe lock. A setup whose shared features changed since then says so.",
        _ => "",
    };

    /// <summary>Folder under the recipes folder for a kind ("" = the recipes folder itself).</summary>
    public static string Folder(string kind) => kind == KeyHints.Recipe ? "" : kind + "s";

    /// <summary>Short symbol used when a file has no picture of its own.</summary>
    public static string Glyph(string kind) => kind switch
    {
        KeyHints.Feature => "◆",
        KeyHints.Engine => "⚙",
        KeyHints.Patch => "✎",
        KeyHints.Runtime => "⬇",
        KeyHints.Test => "✓",
        KeyHints.Recipe => "▤",
        KeyHints.Lock => "≡",
        _ => "",
    };

    /// <summary>Up to two capital letters for a name, e.g. "Overwatch 2 (Battle.net)" → "O2".</summary>
    public static string Initials(string name)
    {
        var words = name.Split([' ', '-', '_', '(', ')', '–'], StringSplitOptions.RemoveEmptyEntries);
        var letters = words.Select(w => w.FirstOrDefault(char.IsLetterOrDigit)).Where(c => c != '\0').Take(2).ToArray();
        return letters.Length == 0 ? "?" : new string(letters).ToUpperInvariant();
    }

    /// <summary>A stable colour (hue 0–359) for a name, so the same game always looks the same.</summary>
    public static int Hue(string name)
    {
        var h = 17;
        foreach (var c in name.ToLowerInvariant()) h = unchecked(h * 31 + c);
        return Math.Abs(h % 360);
    }
}
