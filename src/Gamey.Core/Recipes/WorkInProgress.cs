using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>
/// The `wip:` flag of a game or setup recipe: it runs, but isn't finished. `wip: true` shows the standard warning,
/// `wip: "text"` says what is still missing. The CLI and the desktop app show it before the game is installed or started.
/// </summary>
public static class WorkInProgress
{
    public const string Default = "Work in progress: this game kind of works, but it isn't finished. Expect bugs, stutter or crashes.";

    /// <summary>The warning for a parsed `wip:` value, or null when the flag is off or missing.</summary>
    public static string? FromValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        if (v.Equals("false", StringComparison.OrdinalIgnoreCase) || v.Equals("no", StringComparison.OrdinalIgnoreCase)) return null;
        if (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase)) return Default;
        return $"Work in progress: {v}";
    }

    /// <summary>Reads the top-level `wip:` of a recipe or game file; null when it has none or can't be read.</summary>
    public static string? Read(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var ys = new YamlStream();
            using var reader = new StreamReader(file);
            ys.Load(reader);
            if (ys.Documents.Count == 0 || ys.Documents[0].RootNode is not YamlMappingNode root) return null;
            foreach (var (k, v) in root.Children)
                if (k is YamlScalarNode { Value: "wip" } && v is YamlScalarNode s) return FromValue(s.Value);
            return null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>The warning for a setup recipe by name (recipes/&lt;name&gt;.yml).</summary>
    public static string? ForRecipe(string recipesRoot, string recipe) => Read(Path.Combine(recipesRoot, recipe + ".yml"));
}
