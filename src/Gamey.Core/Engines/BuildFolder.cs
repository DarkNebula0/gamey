namespace Gamey.Core.Engines;

/// <summary>
/// Where engines are built. Autotools and make take a path apart at its spaces, so a Gamey folder like
/// "~/Library/Application Support/Gamey" (the default) or "/Volumes/T7 Shield/Gamey" can keep games and finished engines,
/// but nothing can be compiled in it. Then the sources, tools and work files go to ~/Library/Gamey instead.
/// </summary>
public static class BuildFolder
{
    public static string For(string home) => For(home, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static string For(string home, string user)
    {
        if (IsSafe(home)) return home;
        var own = Path.Combine(user, "Library", "Gamey");
        return IsSafe(own) ? own : $"/Users/Shared/Gamey-{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(user)))[..8].ToLowerInvariant()}";
    }

    public static bool IsSafe(string path) => path.All(c => char.IsAsciiLetterOrDigit(c) || "/._-+@".Contains(c));
}
