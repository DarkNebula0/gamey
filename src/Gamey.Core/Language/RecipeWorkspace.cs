using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Gamey.Core.Recipes;
using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Language;

/// <summary>A file under recipes/ as the editor needs it: what it is called, what it says about itself, what it offers.</summary>
public sealed class RecipeEntry
{
    public required string Kind { get; init; }
    /// <summary>The file name without .yml: "fx", or "fx@1.0" for an older variant of a feature.</summary>
    public required string Name { get; init; }
    /// <summary>The name other files use for it: "fx" for both features/fx.yml and features/fx@1.0.yml.</summary>
    public string BaseName { get; init; } = "";
    /// <summary>A features/&lt;name&gt;@&lt;version&gt;.yml file: an older version kept for the setups still locked on it.</summary>
    public bool IsVariant { get; init; }
    public required string File { get; init; }
    public string? Title { get; init; }
    public string? Description { get; init; }
    /// <summary>`version:` (a feature without one is 1.0; a variant's version is the one in its file name).</summary>
    public FixVersion? Version { get; init; }
    /// <summary>`scope:` in one line ("generic", "graphics_api: dx12").</summary>
    public string? Scope { get; init; }
    public string? Wip { get; init; }
    /// <summary>Feature options or runtime options (of every version), name → description.</summary>
    public Dictionary<string, string> Options { get; } = new();
    /// <summary>Debug tags: name → (kind, description).</summary>
    public Dictionary<string, (string Kind, string Description)> DebugTags { get; } = new();
    /// <summary>Runtime versions.</summary>
    public List<string> Versions { get; } = new();
    /// <summary>`native:` library names a feature builds.</summary>
    public List<string> Natives { get; } = new();
    /// <summary>What it points at: ("feature", "metal", line) …, for "used by".</summary>
    public List<(string Kind, string Name, int Line)> Uses { get; } = new();
}

/// <summary>
/// Every file under a recipes folder, read once and refreshed one file at a time: what completion, hover, go-to and
/// "used by" need. It only reads; checking is <see cref="RecipeResolver"/>'s job.
/// </summary>
public sealed class RecipeWorkspace
{
    public string Root { get; }
    private readonly ConcurrentDictionary<string, RecipeEntry> _byFile = new(StringComparer.Ordinal);

    public RecipeWorkspace(string root)
    {
        Root = Path.GetFullPath(root);
        Reload();
    }

    public IEnumerable<RecipeEntry> All => _byFile.Values;
    /// <summary>The files of a kind other files can name (a feature's older @version variants are left out: see <see cref="Variants"/>).</summary>
    public IEnumerable<RecipeEntry> OfKind(string kind) => _byFile.Values.Where(e => e.Kind == kind && !e.IsVariant).OrderBy(e => e.Name, StringComparer.Ordinal);

    /// <summary>Every version a feature exists in (the current file and its @version files), newest first.</summary>
    public IReadOnlyList<RecipeEntry> Variants(string feature) =>
        _byFile.Values.Where(e => e.Kind == KeyHints.Feature && e.BaseName == feature && e.Version is not null)
            .OrderByDescending(e => e.Version!.Value).ThenBy(e => e.IsVariant).ToList();

    /// <summary>The folder (relative to the root) where a kind's files live by name.</summary>
    public static string FolderOf(string kind) => kind switch
    {
        KeyHints.Feature => "features", KeyHints.Patch => "patches", KeyHints.Engine => "engines", KeyHints.Runtime => "runtimes",
        KeyHints.Test => "tests", KeyHints.Game => "games", KeyHints.Lock => "locks", _ => "",
    };

    public RecipeEntry? Find(string kind, string name) =>
        _byFile.TryGetValue(Path.GetFullPath(Path.Combine(Root, FolderOf(kind), name + ".yml")), out var e) ? e : null;

    public RecipeEntry? ForFile(string path) => _byFile.TryGetValue(Path.GetFullPath(path), out var e) ? e : null;

    /// <summary>Files that point at a feature, recipe, runtime, patch or test, with the line (1-based).</summary>
    public IEnumerable<(RecipeEntry By, int Line)> UsedBy(string kind, string name) =>
        _byFile.Values.SelectMany(e => e.Uses.Where(u => u.Kind == kind && u.Name == name).Select(u => (e, u.Line)))
            .OrderBy(x => x.e.File, StringComparer.Ordinal);

    public void Reload()
    {
        _byFile.Clear();
        if (!Directory.Exists(Root)) return;
        foreach (var f in Directory.EnumerateFiles(Root, "*.yml", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Root, f);
            if (rel.StartsWith("cache" + Path.DirectorySeparatorChar)) continue;
            Update(f, null);
        }
    }

    /// <summary>Reads one file again (from <paramref name="text"/> when the editor has unsaved changes), or forgets it when it is gone.</summary>
    public void Update(string path, string? text)
    {
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return;
        if (text is null && !File.Exists(full)) { _byFile.TryRemove(full, out _); return; }
        try { _byFile[full] = Read(full, text ?? File.ReadAllText(full)); }
        catch (IOException) { _byFile.TryRemove(full, out _); }
    }

    private static readonly Regex UseLine = new(@"^\s*(?:-\s+)?(?<kind>feature|recipe|runtime|patch)\s*:\s*[""']?(?<name>[A-Za-z0-9_.\-]+)");

    public static RecipeEntry Read(string path, string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var kind = YamlContext.KindOf(lines);
        YamlMappingNode? root = null;
        try
        {
            var ys = new YamlStream();
            ys.Load(new StringReader(text));
            root = ys.Documents.Count > 0 ? ys.Documents[0].RootNode as YamlMappingNode : null;
        }
        catch (YamlDotNet.Core.YamlException) { }

        string? S(YamlMappingNode? m, string k) => m is not null && m.Children.TryGetValue(new YamlScalarNode(k), out var v) && v is YamlScalarNode s ? s.Value : null;
        YamlNode? N(YamlMappingNode? m, string k) => m is not null && m.Children.TryGetValue(new YamlScalarNode(k), out var v) ? v : null;

        var name = Path.GetFileNameWithoutExtension(path);
        var at = kind == KeyHints.Feature ? name.IndexOf('@') : -1;
        FixVersion? version = FixVersion.TryParse(S(root, "version"), out var v) ? v : kind == KeyHints.Feature ? new FixVersion(1, 0) : null;
        if (at > 0) version = FixVersion.TryParse(name[(at + 1)..], out var fv) ? fv : null;   // what the resolver goes by
        var entry = new RecipeEntry
        {
            Kind = kind,
            Name = name,
            BaseName = at > 0 ? name[..at] : name,
            IsVariant = at > 0,
            File = path,
            Title = S(root, "name"),
            Description = S(root, "description"),
            Version = version,
            Scope = N(root, "scope") is { } sc ? OneLine(sc) : null,
            Wip = S(root, "wip"),
        };
        if (N(root, "options") is YamlMappingNode opts)
            foreach (var (k, o) in opts.Children)
                if (k is YamlScalarNode { Value: { } on }) entry.Options[on] = S(o as YamlMappingNode, "description") ?? "";
        if (N(root, "debug") is YamlMappingNode dbg)
            foreach (var (k, o) in dbg.Children)
                if (k is YamlScalarNode { Value: { } tn }) entry.DebugTags[tn] = (S(o as YamlMappingNode, "kind") ?? "log", S(o as YamlMappingNode, "description") ?? "");
        if (N(root, "native") is YamlSequenceNode natives)
            foreach (var n in natives.Children)
                if (S(n as YamlMappingNode, "name") is { } nn) entry.Natives.Add(nn);
        if (N(root, "versions") is YamlMappingNode versions)
            foreach (var (k, vn) in versions.Children)
            {
                if (k is YamlScalarNode { Value: { } ver }) entry.Versions.Add(ver);
                if (N(vn as YamlMappingNode, "options") is YamlMappingNode vopts)
                    foreach (var (ok, o) in vopts.Children)
                        if (ok is YamlScalarNode { Value: { } on }) entry.Options.TryAdd(on, S(o as YamlMappingNode, "description") ?? "");
            }

        for (var i = 0; i < lines.Length; i++)
        {
            var m = UseLine.Match(lines[i]);
            if (m.Success) entry.Uses.Add((m.Groups["kind"].Value, m.Groups["name"].Value, i + 1));
        }
        // extends: <feature> [range]
        if (kind == KeyHints.Feature && N(root, "extends") is YamlScalarNode { Value: { } ext } en && ext.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var baseFeature, ..])
            entry.Uses.Add((KeyHints.Feature, baseFeature, (int)en.Start.Line));
        // tests: [metal] / - metal, and a lock's recipe:
        if (N(root, "tests") is YamlSequenceNode tests)
            foreach (var t in tests.Children)
                if (t is YamlScalarNode { Value: { } tn }) entry.Uses.Add((KeyHints.Test, tn, (int)t.Start.Line));
        if (kind == KeyHints.Patch && N(root, "after") is YamlSequenceNode after)
            foreach (var t in after.Children)
                if (t is YamlScalarNode { Value: { } pn }) entry.Uses.Add((KeyHints.Patch, pn, (int)t.Start.Line));
        if (kind == KeyHints.Recipe && S(root, "engine") is { } eng) entry.Uses.Add((KeyHints.Engine, eng, (int)N(root, "engine")!.Start.Line));
        return entry;
    }

    /// <summary>A small YAML value as one line: "generic", "graphics_api: dx11, dx12; game: Endfield.exe".</summary>
    public static string OneLine(YamlNode n) => n switch
    {
        YamlScalarNode s => s.Value ?? "",
        YamlSequenceNode q => string.Join(", ", q.Children.Select(OneLine)),
        YamlMappingNode m => string.Join("; ", m.Children.Select(kv => $"{OneLine(kv.Key)}: {OneLine(kv.Value)}")),
        _ => "",
    };

    /// <summary>The recipes folder a file belongs to: the nearest folder above it called "recipes", or null.</summary>
    public static string? RootFor(string file)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        while (dir is not null)
        {
            if (Path.GetFileName(dir) == "recipes") return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }
}
