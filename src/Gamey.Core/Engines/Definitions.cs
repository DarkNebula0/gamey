using Gamey.Core.Util;
using System.Text.RegularExpressions;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Gamey.Core.Engines;

/// <summary>A problem found in a patch or engine definition. Errors block; warnings inform.</summary>
public sealed record DefinitionProblem(bool IsError, string Message, string? Hint = null);

internal static class DefYaml
{
    public static readonly IDeserializer De = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    public static readonly Regex Sha = new("^[a-f0-9]{64}$", RegexOptions.Compiled);
}

public sealed class PatchSource
{
    public string? Url { get; set; }
    public string? File { get; set; }
    /// <summary>The patch itself as text in the recipe (diff: |), so a patch Gamey wrote needs no file next to it.</summary>
    public string? Diff { get; set; }
    public string? Sha256 { get; set; }
    public int Strip { get; set; } = 1;
}

/// <summary>recipes/patches/&lt;name&gt;.yml – one source patch, pinned by hash.</summary>
public sealed class PatchDefinition
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Author { get; set; }
    /// <summary>Raised when what the patch does changes; locks compare it (see RecipeLock). Not part of the engine fingerprint.</summary>
    public int? Version { get; set; }
    /// <summary>`scope:` as written – "generic" or a mapping (see FixScope). Not part of the engine fingerprint.</summary>
    public object? Scope { get; set; }
    public string? Target { get; set; } = "wine";
    public string? Base { get; set; }
    public string? License { get; set; }
    public PatchSource? Source { get; set; }
    public List<string> After { get; set; } = new();
    public List<string> Provides { get; set; } = new();

    [YamlIgnore] public string Id { get; set; } = "";
    [YamlIgnore] public string FilePath { get; set; } = "";

    public static PatchDefinition Parse(string yaml, string filePath)
    {
        var def = DefYaml.De.Deserialize<PatchDefinition>(yaml) ?? new PatchDefinition();
        def.FilePath = filePath;
        def.Id = Path.GetFileNameWithoutExtension(filePath);
        return def;
    }

    public static PatchDefinition Load(string filePath) => Parse(File.ReadAllText(filePath), filePath);

    public IReadOnlyList<DefinitionProblem> Validate()
    {
        var p = new List<DefinitionProblem>();
        if (string.IsNullOrWhiteSpace(Base))
            p.Add(new(true, "This patch doesn't say which Wine it is for.", "Add a line like:  base: crossover-26.3"));
        if (Source is null || new[] { Source.Url, Source.File, Source.Diff }.Count(s => !string.IsNullOrWhiteSpace(s)) != 1)
            p.Add(new(true, "A patch needs exactly one place to get it from: 'url', 'file' or 'diff'.", "Under 'source:' add  url: https://…  or  diff: |  followed by the patch text"));
        else if (Source.Diff is { } d && Source.Sha256 is { } s && DefYaml.Sha.IsMatch(s) && Hashing.Sha256Text(d) != s)
            p.Add(new(true, $"The patch text has changed since it was pinned (sha256 now {Hashing.Sha256Text(d)}).", "If you changed it on purpose, put the new sha256 under 'source:'."));
        if (Source is not null && (Source.Sha256 is null || !DefYaml.Sha.IsMatch(Source.Sha256)))
            p.Add(new(true, "The patch needs its sha256 (64 lowercase hex characters) so nobody can swap its contents.",
                "Get it with:  shasum -a 256 the-file.patch"));
        if (Source is { Strip: < 0 }) p.Add(new(true, "'strip' can't be negative."));
        if (string.IsNullOrWhiteSpace(License)) p.Add(new(false, "No license is named for this patch.", "Add a line like:  license: LGPL-2.1-or-later"));
        if (Version is < 1) p.Add(new(true, "'version' is a whole number from 1 up.", "Write it as:  version: 1"));
        if (Scope is not null)
        {
            var problems = new List<(string Message, int Line)>();
            Gamey.Core.Recipes.FixScope.FromObject(Scope, problems);
            foreach (var (msg, _) in problems) p.Add(new(false, msg));
        }
        return p;
    }
}

public sealed class EngineBase
{
    public string? Id { get; set; }
    public string? Url { get; set; }
    public string? Sha256 { get; set; }
    /// <summary>Folder inside the archive that holds the Wine sources, e.g. sources/wine.</summary>
    public string? Subtree { get; set; }
}

/// <summary>One thing to run while building: a program with arguments, or an inline shell script.</summary>
public sealed class BuildStep
{
    public string? Name { get; set; }
    /// <summary>The program to run (use either 'run' or 'script').</summary>
    public string? Run { get; set; }
    public string? Script { get; set; }
    public List<string> Arguments { get; set; } = new();
    public Dictionary<string, string> Environment { get; set; } = new();
    /// <summary>x86_64 runs the step as an Intel program under Rosetta. Empty: as native as the tools are.</summary>
    public string? Arch { get; set; }
    /// <summary>"source" (default) or "build".</summary>
    public string? Cwd { get; set; }
}

/// <summary>A tool or library the engine's build needs, built or unpacked before Wine itself.</summary>
public sealed class EngineDependency
{
    public string? Name { get; set; }
    /// <summary>"tool" (runs while building, installed once and shared) or "library" (linked into this engine).</summary>
    public string? Role { get; set; } = "library";
    public string? Url { get; set; }
    public string? Sha256 { get; set; }
    /// <summary>Folder inside the archive that holds the source (the archive's top folder, usually).</summary>
    public string? Subtree { get; set; }
    /// <summary>Take the source from the engine's own base archive instead of downloading, e.g. sources/freetype.</summary>
    public string? FromBase { get; set; }
    public List<BuildStep> Steps { get; set; } = new();
}

/// <summary>recipes/engines/&lt;name&gt;.yml – where Wine's source comes from and how to build it.</summary>
public sealed class EngineDefinition
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Author { get; set; }
    public EngineBase? Base { get; set; }
    public string? Architecture { get; set; } = "x86_64";
    public List<string> Needs { get; set; } = new();
    public List<EngineDependency> Dependencies { get; set; } = new();
    public List<BuildStep> Build { get; set; } = new();
    /// <summary>Settings every bottle using this engine gets (e.g. DYLD_FALLBACK_LIBRARY_PATH). {engine} is the engine's folder.</summary>
    public Dictionary<string, string> Environment { get; set; } = new();
    public List<string> Provides { get; set; } = new();

    [YamlIgnore] public string Id { get; set; } = "";
    [YamlIgnore] public string FilePath { get; set; } = "";

    public static EngineDefinition Parse(string yaml, string filePath)
    {
        var def = DefYaml.De.Deserialize<EngineDefinition>(yaml) ?? new EngineDefinition();
        def.FilePath = filePath;
        def.Id = Path.GetFileNameWithoutExtension(filePath);
        return def;
    }

    public static EngineDefinition Load(string filePath) => Parse(File.ReadAllText(filePath), filePath);

    public IReadOnlyList<DefinitionProblem> Validate()
    {
        var p = new List<DefinitionProblem>();
        if (Base is null || string.IsNullOrWhiteSpace(Base.Id))
            p.Add(new(true, "An engine needs a base id so patches can say which Wine they fit.", "Under 'base:' add  id: crossover-26.3"));
        if (Base is null || string.IsNullOrWhiteSpace(Base.Url))
            p.Add(new(true, "An engine needs the web address of its Wine source.", "Under 'base:' add  url: https://…/sources.tar.gz"));
        if (Base is not null && string.IsNullOrWhiteSpace(Base.Sha256))
            p.Add(new(false, "The source download isn't pinned to a sha256 yet.", "Run:  gamey engine fetch " + Id + "  and add the printed sha256 under 'base:'."));
        else if (Base is { Sha256: { } s } && !DefYaml.Sha.IsMatch(s))
            p.Add(new(true, "The sha256 must be 64 lowercase hex characters."));
        if (Architecture is not ("x86_64" or "arm64"))
            p.Add(new(true, $"Unknown architecture '{Architecture}'.", "Use x86_64 (runs under Rosetta) or arm64."));
        foreach (var (step, i) in Build.Select((s, i) => (s, i + 1)))
            ValidateStep(step, $"Build step {i}", p);

        var names = new HashSet<string>();
        foreach (var d in Dependencies)
        {
            var label = $"Dependency '{d.Name}'";
            if (string.IsNullOrWhiteSpace(d.Name)) { p.Add(new(true, "Every dependency needs a name.")); continue; }
            if (!names.Add(d.Name)) p.Add(new(true, $"{label} is listed twice."));
            if (d.Role is not ("tool" or "library")) p.Add(new(true, $"{label} has role '{d.Role}'.", "Use 'tool' (runs while building) or 'library' (linked into Wine)."));
            if (string.IsNullOrWhiteSpace(d.Url) == string.IsNullOrWhiteSpace(d.FromBase))
                p.Add(new(true, $"{label} needs exactly one source: 'url' or 'from_base'."));
            if (!string.IsNullOrWhiteSpace(d.Url) && (d.Sha256 is null || !DefYaml.Sha.IsMatch(d.Sha256)))
                p.Add(new(true, $"{label} needs its sha256 so the download can be checked.", "Get it with:  shasum -a 256 the-file"));
            if (d.Steps.Count == 0) p.Add(new(true, $"{label} has no steps to build or install it."));
            foreach (var (step, i) in d.Steps.Select((s, i) => (s, i + 1)))
                ValidateStep(step, $"{label}, step {i}", p);
        }
        foreach (var (k, v) in Environment) CheckPlaceholders(v, $"Engine setting {k}", BuildPlaceholders.EnvironmentNames, p);
        return p;
    }

    private static void ValidateStep(BuildStep step, string label, List<DefinitionProblem> p)
    {
        if (string.IsNullOrWhiteSpace(step.Name)) p.Add(new(true, $"{label} needs a 'name'."));
        if (string.IsNullOrWhiteSpace(step.Run) == string.IsNullOrWhiteSpace(step.Script))
            p.Add(new(true, $"{label} needs exactly one of 'run' (a program) or 'script'."));
        if (step.Arch is not (null or "" or "x86_64" or "arm64"))
            p.Add(new(true, $"{label} has arch '{step.Arch}'.", "Use x86_64 (an Intel program under Rosetta) or leave it out."));
        if (step.Cwd is not (null or "" or "source" or "build"))
            p.Add(new(true, $"{label} has cwd '{step.Cwd}'.", "Use 'source' or 'build'."));
        foreach (var text in step.Arguments.Concat(step.Environment.Values).Append(step.Run).Append(step.Script))
            CheckPlaceholders(text, label, BuildPlaceholders.StepNames, p);
    }

    private static void CheckPlaceholders(string? text, string label, IReadOnlySet<string> known, List<DefinitionProblem> p)
    {
        foreach (var name in BuildPlaceholders.Used(text).Where(n => !known.Contains(n)).Distinct())
            p.Add(new(true, $"{label} uses {{{name}}}, which isn't a known placeholder.", $"Known: {string.Join(", ", known.Order().Select(k => "{" + k + "}"))}"));
    }
}
