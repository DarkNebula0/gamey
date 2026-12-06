using System.Security.Cryptography;
using System.Text;

namespace Gamey.Core.Warmup;

/// <summary>Finds a game's install inside a bottle and tells its version from the files the recipe names.</summary>
public static class GameInstall
{
    private static readonly string[] Skipped = ["windows", "users", "ProgramData"];

    /// <summary>The folder of the game's program under the bottle's drive C: (looked for once, then remembered in <paramref name="rememberIn"/>).</summary>
    public static string? Find(string driveC, string program, string rememberIn)
    {
        if (File.Exists(rememberIn) && File.ReadAllText(rememberIn).Trim() is { Length: > 0 } rel && File.Exists(Path.Combine(driveC, rel, program))) return Path.Combine(driveC, rel);
        if (!Directory.Exists(driveC)) return null;
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 8, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        foreach (var top in Directory.GetDirectories(driveC).Where(d => !Skipped.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)).OrderBy(d => d, StringComparer.Ordinal))
            foreach (var hit in Directory.EnumerateFiles(top, program, options))
            {
                var dir = Path.GetDirectoryName(hit)!;
                Directory.CreateDirectory(Path.GetDirectoryName(rememberIn)!);
                File.WriteAllText(rememberIn, Path.GetRelativePath(driveC, dir) + "\n");
                return dir;
            }
        return null;
    }

    /// <summary>Files under <paramref name="root"/> matching a pattern whose segments may contain * and ? (not **), relative paths with forward slashes.</summary>
    public static IEnumerable<string> Glob(string root, string pattern)
    {
        IEnumerable<string> dirs = [root];
        var parts = pattern.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var last = i == parts.Length - 1;
            var part = parts[i];
            var next = new List<string>();
            foreach (var d in dirs)
            {
                if (!Directory.Exists(d)) continue;
                if (!part.Contains('*') && !part.Contains('?')) { var p = Path.Combine(d, part); if (last ? File.Exists(p) : Directory.Exists(p)) next.Add(p); continue; }
                next.AddRange(last ? Directory.EnumerateFiles(d, part) : Directory.EnumerateDirectories(d, part));
            }
            dirs = next;
        }
        return dirs.Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal);
    }

    /// <summary>A fingerprint of the files that tell the game's version: their names and contents. Changes when the game updates, not when the game is only played.</summary>
    public static string VersionFingerprint(string installDir, IEnumerable<string> patterns, out int files)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        files = 0;
        foreach (var rel in patterns.SelectMany(p => Glob(installDir, p)).Distinct(StringComparer.Ordinal).OrderBy(f => f, StringComparer.Ordinal))
        {
            files++;
            h.AppendData(Encoding.UTF8.GetBytes(rel + "\n"));
            using var s = File.OpenRead(Path.Combine(installDir, rel));
            h.AppendData(SHA256.HashData(s));
        }
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    }
}
