using System.Text.RegularExpressions;
using Gamey.Core.Bottles;

namespace Gamey.Core.Icons;

/// <summary>
/// Pictures of a game that are on this Mac anyway: the wide picture Steam keeps for its library, and the icon inside the
/// game's program. Nothing is downloaded, and nothing is written into the game or Steam.
/// </summary>
public static class GameArt
{
    /// <summary>Steam's wide library picture of a game; Steam has it once the game was shown in its library.</summary>
    public static string? Cover(string home, string appId)
    {
        if (!Regex.IsMatch(appId, @"^\d+$")) return null;
        var dir = Path.Combine(SharedSteam.Dir(home), "appcache", "librarycache", appId);
        return Files(dir, "library_hero.jpg", 1).FirstOrDefault();
    }

    /// <summary>The icon of the game's program under <paramref name="folder"/>, kept in <paramref name="cache"/> once it was found.</summary>
    public static byte[]? Icon(string cache, string game, string folder, string program, int depth = 8)
    {
        var cached = Path.Combine(cache, $"{game}.ico");
        try
        {
            if (File.Exists(cached)) return File.ReadAllBytes(cached);
            var icon = Files(folder, program, depth).Select(ProgramIcon.Read).FirstOrDefault(i => i is not null);
            if (icon is null) return null;
            Directory.CreateDirectory(cache);
            File.WriteAllBytes(cached, icon);
            return icon;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Links are not followed: a bottle's folders lead to the Mac's own disk.</summary>
    private static IEnumerable<string> Files(string folder, string name, int depth) => !Directory.Exists(folder) ? [] :
        Directory.EnumerateFiles(folder, name, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = depth, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = FileAttributes.ReparsePoint });
}
