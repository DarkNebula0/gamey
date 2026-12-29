namespace Gamey.Core.Recipes;

/// <summary>What stands in for a picture: a symbol, letters and a colour.</summary>
public static class RecipeGroups
{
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
