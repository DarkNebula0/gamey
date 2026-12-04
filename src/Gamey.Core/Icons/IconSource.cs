namespace Gamey.Core.Icons;

public enum IconKind { None, File, Url, DataUri }

/// <summary>
/// What a recipe's `icon:` line points at. Recipes only carry pointers, never bundled pictures:
/// a file beside the recipe, an https link, or a base64 data: URI.
/// </summary>
public sealed record IconSource(IconKind Kind, string Value)
{
    public const int MaxBytes = 1_000_000;
    private static readonly string[] DataTypes = ["image/png", "image/jpeg", "image/webp", "image/gif"];

    public static IconSource Classify(string? icon)
    {
        var v = icon?.Trim();
        if (string.IsNullOrEmpty(v)) return new(IconKind.None, "");
        if (v.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return new(IconKind.DataUri, v);
        if (v.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return new(IconKind.Url, v);
        if (v.Contains("://")) return new(IconKind.None, v);   // http:, ftp:, … are not accepted
        return new(IconKind.File, v);
    }

    /// <summary>A plain-language problem with the icon line, or null if it can be used.</summary>
    public static string? Describe(string? icon, string recipeFile)
    {
        var src = Classify(icon);
        if (string.IsNullOrWhiteSpace(icon)) return null;
        switch (src.Kind)
        {
            case IconKind.None:
                return $"The icon '{icon}' can't be used. Links must start with https://.";
            case IconKind.File:
                var path = ResolveFile(src.Value, recipeFile);
                if (path is null) return $"The icon file '{icon}' must stay inside the recipes folder.";
                return File.Exists(path) ? null : $"The icon file '{icon}' wasn't found (looked for {path}).";
            case IconKind.DataUri:
                return DecodeDataUri(src.Value) is null
                    ? $"The embedded icon isn't a valid image (png, jpeg, webp or gif, at most {MaxBytes / 1000} kB)."
                    : null;
            default:
                return null;
        }
    }

    /// <summary>Full path of an icon file, or null if it would escape the folder holding the recipe's root (the recipes folder).</summary>
    public static string? ResolveFile(string value, string recipeFile)
    {
        if (Path.IsPathRooted(value)) return null;
        var dir = Path.GetDirectoryName(Path.GetFullPath(recipeFile)) ?? "";
        var root = RecipesRootOf(dir);
        var full = Path.GetFullPath(Path.Combine(dir, value));
        var rel = Path.GetRelativePath(root, full);
        return rel.StartsWith("..") || Path.IsPathRooted(rel) ? null : full;
    }

    /// <summary>The recipes folder is the nearest parent that has a games/, features/ or engines/ folder next to it; else the file's own folder.</summary>
    private static string RecipesRootOf(string dir)
    {
        for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "features")) || Directory.Exists(Path.Combine(d.FullName, "engines")))
                return d.FullName;
        return dir;
    }

    public static byte[]? DecodeDataUri(string uri)
    {
        var comma = uri.IndexOf(',');
        if (comma < 0) return null;
        var head = uri[5..comma];
        var parts = head.Split(';');
        if (!DataTypes.Contains(parts[0].ToLowerInvariant()) || !parts.Contains("base64", StringComparer.OrdinalIgnoreCase)) return null;
        var b64 = uri[(comma + 1)..];
        if (b64.Length > MaxBytes * 4 / 3 + 8) return null;
        try
        {
            var bytes = Convert.FromBase64String(b64);
            return bytes.Length is > 0 and <= MaxBytes ? bytes : null;
        }
        catch (FormatException) { return null; }
    }
}
