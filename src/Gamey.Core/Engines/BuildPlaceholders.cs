using System.Text.RegularExpressions;

namespace Gamey.Core.Engines;

/// <summary>
/// Words in braces usable in engine build steps. {source} and {build} are the folders of the thing being built
/// (Wine, or a dependency); {prefix} is where a dependency installs (tools: their own folder, libraries: the shared
/// {deps} folder). A shell's own ${VARIABLE} is left alone.
/// </summary>
public static class BuildPlaceholders
{
    /// <summary>Usable in steps.</summary>
    public static readonly IReadOnlySet<string> StepNames = new HashSet<string>
    {
        "home", "work", "downloads", "tools", "deps", "install", "engine", "jobs", "sdk", "source", "build", "prefix",
    };

    /// <summary>Usable in the engine's own 'environment:' (the settings bottles get).</summary>
    public static readonly IReadOnlySet<string> EnvironmentNames = new HashSet<string> { "engine", "home" };

    private static readonly Regex Word = new(@"(?<!\$)\{([a-z_]+)\}", RegexOptions.Compiled);

    public static IEnumerable<string> Used(string? text) =>
        text is null ? [] : Word.Matches(text).Select(m => m.Groups[1].Value);

    public static string Expand(string text, IReadOnlyDictionary<string, string> values) =>
        Word.Replace(text, m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
}
