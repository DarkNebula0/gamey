using System.Security.Cryptography;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Gamey.Core.Engines;

/// <summary>The sha256 of every file of an imported runtime, written at import so later checks can tell if anything changed.</summary>
public static class RuntimeManifest
{
    /// <summary>Relative path (with /) → sha256 of every regular file under <paramref name="dir"/>, except runtime.yml. Symlinks are not followed.</summary>
    public static SortedDictionary<string, string> Compute(string dir)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(dir)) return result;
        foreach (var file in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            var rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
            if (rel == "runtime.yml") continue;
            if (new FileInfo(file).LinkTarget is not null) continue;
            result[rel] = Hash(file);
        }
        return result;
    }

    public static string Hash(string file)
    {
        using var fs = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private sealed class Stored { public Dictionary<string, string> Hashes { get; set; } = new(); }
    private static readonly IDeserializer De = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).IgnoreUnmatchedProperties().Build();

    /// <summary>What runtime.yml recorded at import (empty for an import made before checksums were recorded).</summary>
    public static IReadOnlyDictionary<string, string> Recorded(string dir)
    {
        var file = Path.Combine(dir, "runtime.yml");
        if (!File.Exists(file)) return new Dictionary<string, string>();
        try { return De.Deserialize<Stored>(File.ReadAllText(file))?.Hashes ?? new(); }
        catch (Exception) { return new Dictionary<string, string>(); }
    }

    public static string ToYaml(IReadOnlyDictionary<string, string> hashes) =>
        "hashes:\n" + string.Concat(hashes.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => $"  \"{h.Key}\": {h.Value}\n"));
}
