using System.Security.Cryptography;
using Gamey.Core.Recipes;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Gamey.Core.Bottles;

public static class BottleStatus
{
    public const string Created = "created";
    public const string NeedsWine = "needs-wine";
    /// <summary>The recipe needs an engine (a specially built Wine) that hasn't been built yet.</summary>
    public const string NeedsEngine = "needs-engine";
    /// <summary>A runtime the recipe uses (Apple's D3DMetal…) hasn't been imported yet.</summary>
    public const string NeedsRuntime = "needs-runtime";
    public const string Ready = "ready";
    public const string Failed = "failed";
}

/// <summary>bottle.yml – who the bottle is and the settings it was configured with.</summary>
public sealed class BottleConfig
{
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Recipe { get; set; } = "";
    /// <summary>The game (recipes/games/&lt;id&gt;.yml) this bottle was installed for, if it came from the Library.</summary>
    public string? Game { get; set; }
    /// <summary>The tested recipe version (a git commit) this bottle stays on; empty: it follows the newest recipes. See <see cref="RecipeHistory"/>.</summary>
    public string? RecipeCommit { get; set; }
    public string Status { get; set; } = BottleStatus.Created;
    public string Created { get; set; } = "";
    public string? Recreated { get; set; }
    public BottleSettings Settings { get; set; } = new();
    /// <summary>Programs the user pinned as start entries. Bottle state, not recipe: they survive a recreate.</summary>
    public List<PinnedProgram> Programs { get; set; } = new();
    /// <summary>
    /// Features switched on for this bottle only (gamey bottle feature add). Bottle state, not recipe: they survive a
    /// refresh and a recreate, and other bottles made from the same recipe don't get them.
    /// </summary>
    public List<FeatureUse> ExtraFeatures { get; set; } = new();
    /// <summary>Debug tags switched on for this bottle (gamey bottle debug on), as written ("feature:tag" or "tag"). Bottle state like ExtraFeatures.</summary>
    public List<string> DebugTags { get; set; } = new();
    /// <summary>Apple's performance display over the game, as the user switched it; empty: as the recipe says. Bottle state like ExtraFeatures.</summary>
    public bool? PerformanceDisplay { get; set; }
}

/// <summary>A start entry the user chose (a program inside the bottle, with optional arguments).</summary>
public sealed class PinnedProgram
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Arguments { get; set; }
}

/// <summary>A feature as the bottle was built with it: the version Gamey chose from the recipe's range, and a hash of what it does.</summary>
public sealed class LockedFeature
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Hash { get; set; } = "";
    public List<string> Options { get; set; } = new();
}

public sealed class LockedFile
{
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

/// <summary>bottle.lock.yml – exactly what the bottle was built from. Contains no timestamps, so equal inputs give equal bytes.</summary>
public sealed class BottleLock
{
    public string GameyVersion { get; set; } = "";
    public string Recipe { get; set; } = "";
    public List<LockedFile> Files { get; set; } = new();
    public List<RuntimeUse> Runtimes { get; set; } = new();
    public List<LockedFeature> Features { get; set; } = new();
    public string? Engine { get; set; }
    public string? EngineFingerprint { get; set; }
    public List<PatchRef> Patches { get; set; } = new();
    public List<FeatureUse> ExtraFeatures { get; set; } = new();
    public List<NativeRef> Native { get; set; } = new();
    public List<string> DebugTags { get; set; } = new();
    public string? WineProgram { get; set; }

    public static BottleLock Build(string recipeId, ResolveResult resolved, string recipesRoot, string? wineProgram, IReadOnlyList<FeatureUse>? extraFeatures = null)
    {
        var root = System.IO.Path.GetFullPath(recipesRoot);
        return new BottleLock
        {
            GameyVersion = typeof(BottleLock).Assembly.GetName().Version?.ToString(3) ?? "0",
            Recipe = recipeId,
            Files = resolved.Files.Select(f => new LockedFile
            {
                Path = System.IO.Path.GetRelativePath(root, f).Replace('\\', '/'),
                Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))).ToLowerInvariant(),
            }).ToList(),
            Runtimes = resolved.Runtimes.Select(r => new RuntimeUse { Name = r.Name, Version = r.Version, Options = r.Options.ToList() }).ToList(),
            Features = RecipeLock.Take(resolved).Features.Select(kv => new LockedFeature { Name = kv.Key, Version = kv.Value.Version.ToString(), Hash = kv.Value.Hash, Options = kv.Value.Options.ToList() }).ToList(),
            Engine = resolved.Engine,
            EngineFingerprint = resolved.EngineFingerprint,
            Patches = resolved.Patches.Select(p => new PatchRef { Name = p.Name, Sha256 = p.Def.Source?.Sha256 ?? "" }).ToList(),
            ExtraFeatures = extraFeatures?.Select(f => new FeatureUse { Name = f.Name, Options = f.Options.ToList() }).ToList() ?? new(),
            Native = resolved.Natives.Select(n => new NativeRef { Name = n.Name, Feature = n.Feature, Arch = n.Arch, Sha256 = n.Sha256 }).ToList(),
            DebugTags = resolved.DebugTags.ToList(),
            WineProgram = wineProgram,
        };
    }
}

public static class BottleYaml
{
    private static readonly ISerializer Ser = new SerializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .WithQuotingNecessaryStrings()
        .WithTypeConverter(new RegistryValueYaml())
        .Build();

    private static readonly IDeserializer De = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .WithTypeConverter(new RegistryValueYaml())
        .Build();

    public static void Write<T>(string path, T value, string header)
    {
        // Write to a temp file first so a crash never leaves a half-written config behind.
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, header + Ser.Serialize(value));
        File.Move(tmp, path, overwrite: true);
    }

    public static T Read<T>(string path) => De.Deserialize<T>(File.ReadAllText(path));
}
