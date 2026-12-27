using Gamey.Core.Engines;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>
/// Resolves a recipe: follows <c>uses</c> depth-first (recipes, features, runtimes), merges (later/child wins;
/// <c>scripts</c>, <c>setup</c> and <c>launch.arguments</c> lists append, other lists replace), records where each
/// value came from, collects the engine and the ordered source patches the chosen features need.
/// The root document may be an unsaved editor buffer; everything it uses is read from disk.
/// Folders under the recipes root: runtimes/, features/, patches/, engines/.
/// </summary>
public sealed class RecipeResolver
{
    private static readonly string[] MetaKeys = ["name", "description", "author", "kind", "uses", "engine", "game_program", "shader_warmup", "patches", "options", "needs_engine", "conflicts", "icon", "icon_sha256", "wip", "installs", "tests", "native", "wine_dlls", "debug",
        "version", "scope", "game_engine", "graphics_api", "recipe", "tested", "note", "runtimes", "features"];
    private readonly string _root;

    public RecipeResolver(string recipesRoot) => _root = recipesRoot;

    /// <summary>
    /// The feature versions to use, overriding the setup's lock (for `recipe bump` and `recipe impact`, which ask what other
    /// versions would give). Without it, a setup with a lock in recipes/locks/ gets exactly the versions the lock names.
    /// </summary>
    public IReadOnlyDictionary<string, FixVersion>? Locked { get; init; }

    /// <summary>Ignore the setup's lock and take the newest version each recipe's range allows ("what would an update give?").</summary>
    public bool IgnoreLock { get; init; }

    private string RuntimesDir => Path.Combine(_root, "runtimes");
    private string FeaturesDir => Path.Combine(_root, "features");
    private string PatchesDir => Path.Combine(_root, "patches");
    private string EnginesDir => Path.Combine(_root, "engines");

    private sealed record UseRequest(IReadOnlyList<string> Options, string FromPath, int Line);

    private sealed class PatchReq
    {
        public required string Name { get; init; }
        public required string RequestedBy { get; init; }
        public required string File { get; init; }
        public required int Line { get; init; }
        public required IncludeNode Node { get; init; }
        /// <summary>The feature that asked for it, when that feature was switched on for one bottle (extra_features).</summary>
        public string? BottleFeature { get; init; }
    }

    private sealed class Ctx
    {
        public required ResolveResult Res { get; init; }
        public Dictionary<string, EffectiveEntry> Merged { get; } = new();
        public List<string> Order { get; } = new();
        public List<PatchReq> PatchRequests { get; } = new();
        public Dictionary<string, HashSet<string>> VisitedFeatures { get; } = new();
        public IReadOnlyDictionary<string, FixVersion>? LockedVersions { get; init; }
        /// <summary>Every range a feature was asked for with, and the version chosen for it.</summary>
        public Dictionary<string, (FixVersion Version, List<VersionRange> Ranges)> UsedFeatureVersions { get; } = new();
        /// <summary>Versions to choose up front, learned from a run where a later range ruled out the first choice.</summary>
        public IReadOnlyDictionary<string, FixVersion> Narrowed { get; init; } = new Dictionary<string, FixVersion>();
        /// <summary>Found in this run: a version every range of a feature allows, where the first choice didn't fit them all.</summary>
        public Dictionary<string, FixVersion> NarrowNext { get; } = new();
        public bool MayNarrow { get; init; } = true;
        public HashSet<string> VisitedRecipes { get; } = new();
        public string RootKind { get; set; } = KeyHints.Recipe;
        public (string Name, string File, int Line)? EngineChoice { get; set; }
        public SourcedValue? GameProgram { get; set; }
        /// <summary>"feature:option" switched off for one run (gamey start --try -feature:option), and the ones that were found.</summary>
        public HashSet<string> WithoutOptions { get; init; } = new();
        public HashSet<string> WithoutOptionsSeen { get; } = new();
        /// <summary>Set while a bottle's own feature (extra_features) is being visited.</summary>
        public string? BottleFeature { get; set; }
        public List<(string Cap, string Feature, string File, int Line)> NeededCaps { get; } = new();
        public List<(string A, string B, string File, int Line)> Conflicts { get; } = new();
        /// <summary>Scopes of the features, options and patches in use, checked against the recipe at the end.</summary>
        public List<ScopeUse> Scoped { get; } = new();
    }

    /// <summary>A scope to check: what it belongs to ("feature tenprotect-compat"), the feature that brought it, and where it is written.</summary>
    private sealed record ScopeUse(string What, string Feature, FixScope Scope, string File, int Line);

    public const string ShaderWarmupFeature = "shader-warmup";

    public ResolveResult Resolve(string rootText, string rootPath) => Resolve(rootText, rootPath, []);

    /// <summary>
    /// Resolves a recipe plus features one bottle switched on for itself (bottle.yml: extra_features). They are applied
    /// after the recipe, exactly like a last entry under its 'uses', so they win over it and touch no other bottle.
    /// </summary>
    public ResolveResult Resolve(string rootText, string rootPath, IReadOnlyList<FeatureUse> extraFeatures) =>
        Resolve(rootText, rootPath, extraFeatures, []);

    /// <summary>
    /// As above, plus debug tags ("feature:tag" or a unique "tag"). They are applied last, so they win. A tag whose
    /// feature the recipe doesn't use brings that feature in (with its native libraries), so a tag works in any bottle.
    /// </summary>
    public ResolveResult Resolve(string rootText, string rootPath, IReadOnlyList<FeatureUse> extraFeatures, IReadOnlyList<string> debugTags) =>
        Resolve(rootText, rootPath, extraFeatures, debugTags, []);

    /// <summary>
    /// As above, minus options ("feature:option") wherever the recipe or the bottle switches them on: for trying a run
    /// without one (gamey start --try -feature:option). Naming an option that isn't on is an error.
    /// </summary>
    public ResolveResult Resolve(string rootText, string rootPath, IReadOnlyList<FeatureUse> extraFeatures, IReadOnlyList<string> debugTags,
        IReadOnlyCollection<string> withoutOptions)
    {
        // A feature asked for with several ranges gets the newest version all of them allow. Requests are met in 'uses'
        // order, so when a later range rules out what an earlier one chose, resolve again with the common version chosen
        // up front. Nested features could in theory keep changing which ranges are seen, so after a few rounds the
        // conflict is reported as an error instead.
        var narrowed = new Dictionary<string, FixVersion>();
        for (var round = 0; round < 8; round++)
        {
            var (res, next) = ResolveOnce(rootText, rootPath, extraFeatures, debugTags, withoutOptions, narrowed, mayNarrow: true);
            if (next.Count == 0) return res;
            foreach (var (k, v) in next) narrowed[k] = v;
        }
        return ResolveOnce(rootText, rootPath, extraFeatures, debugTags, withoutOptions, narrowed, mayNarrow: false).Item1;
    }

    private (ResolveResult, IReadOnlyDictionary<string, FixVersion>) ResolveOnce(string rootText, string rootPath, IReadOnlyList<FeatureUse> extraFeatures,
        IReadOnlyList<string> debugTags, IReadOnlyCollection<string> withoutOptions, IReadOnlyDictionary<string, FixVersion> narrowed, bool mayNarrow)
    {
        var ctx = new Ctx { Res = new ResolveResult(), WithoutOptions = withoutOptions.ToHashSet(), LockedVersions = LockedFor(rootPath), Narrowed = narrowed, MayNarrow = mayNarrow };
        ctx.Res.Tree = Visit(rootText, rootPath, new List<string>(), ctx, null, null);
        foreach (var extra in extraFeatures)
        {
            var item = new YamlMappingNode { { "feature", extra.Name } };
            if (extra.Options.Count > 0) item.Add("options", new YamlSequenceNode(extra.Options.Select(o => new YamlScalarNode(o))));
            ctx.BottleFeature = extra.Name;
            var child = VisitUse(item, BottleFeaturesLabel, [Path.GetFullPath(rootPath)], ctx);
            ctx.BottleFeature = null;
            child.Note = "this bottle only";
            ctx.Res.Tree.Children.Add(child);
        }
        if (debugTags.Count > 0) ApplyDebugTags(debugTags, rootPath, ctx);
        foreach (var missing in ctx.WithoutOptions.Except(ctx.WithoutOptionsSeen).Order())
            Report(ctx, ctx.Res.Tree, Severity.Error, $"The option '{missing}' isn't switched on in this bottle, so it can't be left out.", null, 1,
                "See which features and options are on:  gamey bottle show <bottle>");
        Finish(ctx, ctx.Res.Tree);
        ExpandGameProgram(ctx);
        if (ctx.RootKind == KeyHints.Recipe)
        {
            CheckScopes(ctx);
            CheckShaderWarmupFeature(rootPath, ctx);
        }
        foreach (var k in ctx.Order) ctx.Res.Effective.Add(ctx.Merged[k]);
        if (ctx.NarrowNext.Count > 0) return (ctx.Res, ctx.NarrowNext);   // resolved again with these; checks would only repeat
        if (ctx.RootKind == KeyHints.Recipe) CheckLock(rootText, rootPath, extraFeatures.Count == 0 && debugTags.Count == 0 && withoutOptions.Count == 0, ctx);
        return (ctx.Res, ctx.NarrowNext);
    }

    // ---------------------------------------------------------------- scopes, warm-up, locks

    /// <summary>The versions a setup's lock names, so the same recipe always gives the same features: null when there is no lock to follow.</summary>
    private IReadOnlyDictionary<string, FixVersion>? LockedFor(string rootPath)
    {
        if (Locked is not null) return Locked;
        if (IgnoreLock) return null;
        var full = Path.GetFullPath(rootPath);
        if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(_root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal)) return null;
        var lockPath = RecipeLock.PathFor(_root, Path.GetFileNameWithoutExtension(full));
        if (!File.Exists(lockPath) || RecipeLock.Read(File.ReadAllText(lockPath), out _) is not { } file) return null;
        return file.Snapshot.Features.ToDictionary(kv => kv.Key, kv => kv.Value.Version);
    }

    /// <summary>Warns when a feature, an option or a patch is for another game, engine, DirectX version or sync mode than the recipe's.</summary>
    private static void CheckScopes(Ctx ctx)
    {
        var res = ctx.Res;
        var facts = new FixScope.RecipeFacts(res.GameProgram, res.GameEngine, res.GraphicsApi,
            ctx.Merged.TryGetValue("wine.sync", out var sync) ? sync.Last.Text : null);
        var warned = new HashSet<string>();
        // features and options first, so a patch isn't reported again when the feature that brought it already was
        foreach (var use in ctx.Scoped.OrderBy(u => u.What.StartsWith("patch ") ? 1 : 0))
        {
            if (use.What.StartsWith("patch ") && warned.Contains(use.Feature)) continue;
            if (use.Scope.Mismatch(facts) is not { } why) continue;
            warned.Add(use.Feature);
            Report(ctx, res.Tree, Severity.Warning, $"{char.ToUpperInvariant(use.What[0])}{use.What[1..]} may not fit this game: {why}.", use.File, use.Line,
                "Leave it out if the game doesn't need it. If it does work here, widen its scope (and say so in its description).");
        }
    }

    /// <summary>
    /// The shader-warmup feature records what the game draws; the recipe's shader_warmup block says how to prepare it. With the
    /// feature and no block the warm-up uses what was recorded in play only (the 'learned' tier), which works for any DirectX 11 game.
    /// </summary>
    private static void CheckShaderWarmupFeature(string rootPath, Ctx ctx)
    {
        var res = ctx.Res;
        var hasFeature = res.Features.Any(f => f.Name == ShaderWarmupFeature);
        if (hasFeature && res.ShaderWarmup is null && res.GameProgram is not null)
            res.ShaderWarmup = new ShaderWarmupSpec { Extractor = "", Tiers = ["learned"] };
        else if (!hasFeature && res.ShaderWarmup is not null)
            Report(ctx, res.Tree, Severity.Warning, "There is a shader_warmup block, but the shader-warmup feature isn't used, so nothing is recorded to prepare.", rootPath, 1,
                "Add to 'uses':  - feature: shader-warmup");
    }

    /// <summary>
    /// A setup with a lock (recipes/locks/&lt;setup&gt;.yml) says when shared features, patches, runtimes or the engine changed
    /// since it was tested. A bottle's own features and debug tags don't count: the lock is compared with the setup alone.
    /// </summary>
    private void CheckLock(string rootText, string rootPath, bool plain, Ctx ctx)
    {
        var full = Path.GetFullPath(rootPath);
        if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(_root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal)) return;
        var name = Path.GetFileNameWithoutExtension(full);
        var lockPath = RecipeLock.PathFor(_root, name);
        if (!File.Exists(lockPath) || ctx.Res.HasErrors) return;
        if (!plain)
        {
            var basis = Resolve(rootText, rootPath);
            ctx.Res.LockTested = basis.LockTested;
            ctx.Res.UntestedChanges.AddRange(basis.UntestedChanges);
            foreach (var d in basis.Diagnostics.Where(d => d.Message.StartsWith(LockWarningStart))) ctx.Res.Diagnostics.Add(d);
            return;
        }
        if (RecipeLock.Read(File.ReadAllText(lockPath), out var problem) is not { } locked)
        {
            Report(ctx, ctx.Res.Tree, Severity.Warning, $"{name}'s lock can't be read: {problem}", lockPath, 1, $"Write it again:  gamey recipe lock {name}");
            return;
        }
        ctx.Res.LockTested = locked.Tested;
        var changes = RecipeLock.Compare(locked.Snapshot, RecipeLock.Take(ctx.Res)).Select(c => c.Change).ToList();
        if (changes.Count == 0) return;
        ctx.Res.UntestedChanges.AddRange(changes);
        var shown = string.Join("; ", changes.Take(6)) + (changes.Count > 6 ? $"; and {changes.Count - 6} more" : "");
        Report(ctx, ctx.Res.Tree, Severity.Warning, $"{LockWarningStart} {name} was tested ({locked.Tested}): {shown}.", rootPath, 1,
            $"Shared features changed for another game can change this one. Play-test {name}, then:  gamey recipe lock {name} --note \"what you tested\"");
    }

    public const string LockWarningStart = "Changed since";

    /// <summary>A lock file opened on its own: compares it with what its setup resolves to now, line by line.</summary>
    private void CheckLockFile(string text, string path, IncludeNode node, Ctx ctx)
    {
        if (RecipeLock.Read(text, out var problem) is not { } locked) { Report(ctx, node, Severity.Error, problem!, path, 1, "Write it again:  gamey recipe lock <setup>"); return; }
        var recipePath = Path.Combine(_root, locked.Recipe + ".yml");
        if (!File.Exists(recipePath)) { Report(ctx, node, Severity.Error, $"There is no setup called '{locked.Recipe}'.", path, 1, "Delete this lock, or lock the setup again under its new name."); return; }
        if (Path.GetFileNameWithoutExtension(path) != locked.Recipe)
            Report(ctx, node, Severity.Warning, $"This lock is for '{locked.Recipe}', so its file should be called {locked.Recipe}.yml.", path, 1);
        var r = new RecipeResolver(_root).Resolve(File.ReadAllText(recipePath), recipePath);
        if (r.HasErrors) { Report(ctx, node, Severity.Warning, $"'{locked.Recipe}' has errors, so it can't be compared with this lock.", path, 1); return; }
        foreach (var (key, change) in RecipeLock.Compare(locked.Snapshot, RecipeLock.Take(r)))
            Report(ctx, node, Severity.Warning, $"{LockWarningStart} it was tested: {change}.", path, locked.Lines.GetValueOrDefault(key, 1),
                $"Play-test {locked.Recipe}, then:  gamey recipe lock {locked.Recipe}");
    }

    /// <summary>`version:` and `scope:` of a feature, its options' scopes, and its body for locks.</summary>
    private static void CollectFixInfo(YamlMappingNode root, string feature, string path, IncludeNode node, Ctx ctx)
    {
        FixVersion? version = null;
        if (Child(root, "version") is { } vn)
        {
            if (vn is YamlScalarNode { Value: { } vt } && FixVersion.TryParse(vt, out var v)) version = v;
            else Report(ctx, node, Severity.Error, "'version' is a number like 1 or 1.2 (major.minor, from 1 up).", path, Line(vn), "Write it as:  version: 1.0");
        }
        // A missing version or scope isn't reported here (small features of one's own don't need them); the shipped recipes
        // must have both, which RecipeStyleTests checks.

        FixScope? scope = null;
        var problems = new List<(string Message, int Line)>();
        if (Child(root, "scope") is { } sn) scope = FixScope.Parse(sn, problems);

        var info = new FixInfo { Name = feature, File = path, Version = version, Scope = scope, Body = RecipeLock.Canonical(root, RecipeLock.FeatureWordsOnly) };
        if (Child(root, "options") is YamlMappingNode opts)
            foreach (var (k, o) in opts.Children)
            {
                if (k is not YamlScalarNode { Value: { } name } || o is not YamlMappingNode om) continue;
                info.OptionBodies[name] = RecipeLock.Canonical(om, new HashSet<string> { "scope" });
                if (Child(om, "scope") is { } os && FixScope.Parse(os, problems) is { } optScope) info.OptionScopes[name] = optScope;
            }
        foreach (var (msg, line) in problems) Report(ctx, node, Severity.Warning, msg, path, line);
        ctx.Res.FixInfo["feature:" + feature] = info;
        if (scope is not null) ctx.Scoped.Add(new ScopeUse($"feature {feature}", feature, scope, path, LineOf(root, "scope")));
    }

    public const string GameProgramWord = "{game_program}";

    /// <summary>
    /// `{game_program}`: the recipe's `game_program` (e.g. Overwatch.exe), so generic features (Game Mode, mouselook…)
    /// name the game without knowing it. Filled in here, so the bottle's settings and the engine stay plain values.
    /// </summary>
    private static void ExpandGameProgram(Ctx ctx)
    {
        if (ctx.GameProgram is { } game)
        {
            ctx.Res.GameProgram = game.Text;
            Set(ctx, new EffectiveEntry("game_program", [game], false));
        }
        foreach (var key in ctx.Order.ToList())
        {
            var e = ctx.Merged[key];
            if (!e.Values.Any(v => v.Text.Contains(GameProgramWord))) continue;
            if (ctx.GameProgram is null)
            {
                if (ctx.RootKind != KeyHints.Recipe) continue;   // a feature on its own: the recipe that uses it fills it in
                var v = e.Values.First(v => v.Text.Contains(GameProgramWord));
                Report(ctx, ctx.Res.Tree, Severity.Error, $"'{key}' uses {GameProgramWord}, but the recipe doesn't say which program is the game.", v.File, v.Line,
                    "Add a line to the game's recipe like:  game_program: Overwatch.exe");
                continue;
            }
            ctx.Merged[key] = e with { Values = e.Values.Select(v => v with { Text = v.Text.Replace(GameProgramWord, ctx.GameProgram.Text) }).ToList() };
        }
    }

    // ---------------------------------------------------------------- files

    /// <summary>`protocol:` is the version of the recipe format (docs/protocol.md). Missing means 1; a newer one than we know is an error.</summary>
    private static void CheckProtocol(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        if (Scalar(root, "protocol") is not { } text) return;
        var line = LineOf(root, "protocol");
        if (!int.TryParse(text, out var n) || n < 1)
            Report(ctx, node, Severity.Error, $"protocol must be a whole number from 1 up, not '{text}'.", path, line, "Write it as:  protocol: 1");
        else if (n > KeyHints.CurrentProtocol)
            Report(ctx, node, Severity.Error, $"This file is written for recipe protocol {n}; this Gamey understands up to {KeyHints.CurrentProtocol}.", path, line, "Update Gamey, or use a version of the recipe written for an older protocol.");
    }

    private IncludeNode Visit(string text, string path, List<string> chain, Ctx ctx, string? expectedKind, UseRequest? use)
    {
        var node = new IncludeNode { Label = Path.GetFileNameWithoutExtension(path), File = path };
        var full = Path.GetFullPath(path);
        chain.Add(full);
        if (!ctx.Res.Files.Contains(full)) ctx.Res.Files.Add(full);
        try
        {
            if (!TryParse(text, path, node, ctx, out var root)) return node;

            var kind = Scalar(root, "kind") ?? KeyHints.Recipe;
            if (!KeyHints.Kinds.Contains(kind))
            {
                Report(ctx, node, Severity.Error, $"Unknown kind '{kind}'.", path, LineOf(root, "kind"),
                    $"Use one of: {string.Join(", ", KeyHints.Kinds)}.");
                kind = KeyHints.Recipe;
            }
            CheckProtocol(root, path, node, ctx);
            if (expectedKind is not null && kind != expectedKind)
            {
                var (file, line) = use is null ? (path, 1) : (use.FromPath, use.Line);
                Report(ctx, node, Severity.Error, $"'{node.Label}' is a {kind}, not a {expectedKind}.", file, line,
                    $"Write it as:  - {kind}: {node.Label}");
                return node;
            }
            if (chain.Count == 1) ctx.RootKind = kind;
            var place = "@" + kind;
            var isBody = kind is KeyHints.Recipe or KeyHints.Feature;

            if (Scalar(root, "name") is null)
                Report(ctx, node, Severity.Warning, $"This {kind} has no name yet.", path, 1, "Add a line like:  name: My game setup");
            CheckKeys(root, place, path, node, ctx);
            if (kind != KeyHints.Game && Scalar(root, "icon") is { } iconValue && Icons.IconSource.Describe(iconValue, path) is { } iconProblem)
                Report(ctx, node, Severity.Warning, iconProblem, path, LineOf(root, "icon"));

            var featureName = Path.GetFileNameWithoutExtension(path).Split('@')[0];   // "name@1.yml" is an older variant of "name"
            if (isBody)
            {
                if (kind == KeyHints.Feature && Scalar(root, "extends") is { } extends)
                {
                    var parts = extends.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var baseItem = new YamlMappingNode { { "feature", parts.Length > 0 ? parts[0] : "" } };
                    if (parts.Length > 1) baseItem.Add("version", parts[1]);
                    node.Children.Add(VisitUse(baseItem, path, chain, ctx));
                }
                if (Child(root, "uses") is { } uses)
                {
                    if (uses is not YamlSequenceNode seq)
                        Report(ctx, node, Severity.Error, "'uses' must be a list.", path, Line(uses),
                            "Write each item on its own line starting with  - recipe: …  - feature: …  or  - runtime: …");
                    else
                        foreach (var item in seq.Children) node.Children.Add(VisitUse(item, path, chain, ctx));
                }
                CheckBodyDetails(root, kind == KeyHints.Feature, path, node, ctx);
            }
            switch (kind)
            {
                case KeyHints.Recipe:
                    if (Scalar(root, "engine") is { } engine) ctx.EngineChoice = (engine, path, LineOf(root, "engine"));
                    if (Scalar(root, "game_program") is { } game)
                    {
                        if (game.Contains('/') || game.Contains('\\') || !game.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            Report(ctx, node, Severity.Error, $"'game_program' is the file name of the game's program, like Overwatch.exe, not '{game}'.", path, LineOf(root, "game_program"));
                        else ctx.GameProgram = new SourcedValue(game, path, LineOf(root, "game_program"));
                    }
                    CollectShaderWarmup(root, path, node, ctx);
                    CollectGameFacts(root, path, node, ctx);
                    break;
                case KeyHints.Feature:
                    CollectFixInfo(root, featureName, path, node, ctx);
                    CollectFeatureRequests(root, featureName, path, node, ctx);
                    CollectTests(root, path, node, ctx);
                    CollectNatives(root, featureName, path, node, ctx);
                    CollectWineDlls(root, featureName, path, node, ctx);
                    CheckDebugTags(root, path, node, ctx);
                    break;
                case KeyHints.Runtime:
                    CheckRuntimeDetails(root, path, node, ctx);
                    break;
                case KeyHints.Lock:
                    CheckLockFile(text, path, node, ctx);
                    break;
                default:
                    ValidateDefinition(kind, text, path, node, ctx);
                    break;
            }

            foreach (var (k, v) in root.Children)
            {
                var key = ((YamlScalarNode)k).Value ?? "";
                if (MetaKeys.Contains(key) || !KeyHints.Allowed[place].Contains(key)) continue;
                Flatten(v, key, path, ctx, node);
            }

            if (kind == KeyHints.Feature && use is not null && ctx.VisitedFeatures.TryGetValue(featureName, out var applied))
                ApplyOptions(root, path, node, ctx, use, applied);
        }
        finally { chain.RemoveAt(chain.Count - 1); }
        return node;
    }

    private bool TryParse(string text, string path, IncludeNode node, Ctx ctx, out YamlMappingNode root)
    {
        root = null!;
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(text));
            if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode m)
            {
                Report(ctx, node, Severity.Error, "This file is empty or isn't a list of settings.", path, 1, "Start with:  name: My recipe");
                return false;
            }
            root = m;
            return true;
        }
        catch (YamlException ex)
        {
            Report(ctx, node, Severity.Error, $"The file can't be read: {ex.Message}", path, (int)ex.Start.Line,
                "Check the spaces at the start of the line – YAML needs consistent indentation (spaces, not tabs).");
            return false;
        }
    }

    // ---------------------------------------------------------------- uses

    private IncludeNode VisitUse(YamlNode item, string fromPath, List<string> chain, Ctx ctx)
    {
        var line = Line(item);
        var node = new IncludeNode { Label = "(unclear)" };
        if (item is not YamlMappingNode m)
        {
            Report(ctx, node, Severity.Error, "Each item under 'uses' needs to say whether it is a recipe, a feature or a runtime.", fromPath, line,
                "Write it as:   - recipe: overwatch-base   or   - feature: metal   or   - runtime: d3dmetal");
            return node;
        }
        CheckKeys(m, "uses", fromPath, node, ctx);

        var recipe = Scalar(m, "recipe");
        var runtime = Scalar(m, "runtime");
        var feature = Scalar(m, "feature");
        if (new[] { recipe, runtime, feature }.Count(x => x is not null) != 1)
        {
            Report(ctx, node, Severity.Error, "Each item under 'uses' needs exactly one of 'recipe:', 'feature:' or 'runtime:'.", fromPath, line);
            return node;
        }
        if (recipe is not null) return UseRecipe(recipe, fromPath, line, chain, ctx);
        if (feature is not null) return UseFeature(feature, m, fromPath, line, chain, ctx);
        return UseRuntime(runtime!, m, fromPath, line, ctx);
    }

    private IncludeNode UseRecipe(string name, string fromPath, int line, List<string> chain, Ctx ctx)
    {
        var node = new IncludeNode { Label = name };
        var target = Path.GetFullPath(Path.Combine(_root, name + ".yml"));
        if (chain.Contains(target))
        {
            var loop = string.Join(" → ", chain.Concat([target]).Select(Path.GetFileNameWithoutExtension));
            Report(ctx, node, Severity.Error, $"These recipes use each other in a loop: {loop}", fromPath, line, "Remove one of the 'uses' lines so the chain ends.");
            return node;
        }
        if (!File.Exists(target))
        {
            var known = Names(_root);
            Report(ctx, node, Severity.Error, $"There is no recipe called '{name}'.", fromPath, line,
                (KeyHints.Suggest(name, known) is { } s ? $"Did you mean '{s}'? " : "") + $"Available recipes: {Join(known)}");
            return node;
        }
        if (!ctx.VisitedRecipes.Add(target)) { node.File = target; node.Note = "already included"; return node; }
        var child = Visit(File.ReadAllText(target), target, chain, ctx, KeyHints.Recipe, new UseRequest([], fromPath, line));
        child.Label = name;
        return child;
    }

    private IncludeNode UseFeature(string name, YamlMappingNode m, string fromPath, int line, List<string> chain, Ctx ctx)
    {
        var node = new IncludeNode { Label = name };
        var options = ParseOptions(m, name, node, fromPath, ctx);
        foreach (var o in options.Where(o => ctx.WithoutOptions.Contains($"{name}:{o}")).ToList())
        {
            ctx.WithoutOptionsSeen.Add($"{name}:{o}");
            options.Remove(o);
        }
        var asked = Scalar(m, "version");
        if (!VersionRange.TryParse(asked, out var range))
        {
            Report(ctx, node, Severity.Error, $"'{asked}' isn't a version range for feature {name}.", fromPath, line,
                "Write ^1 (any 1.x), ^1.2 (1.2 or newer 1.x), 1.2 (exactly) or leave it out for the newest.");
            return node;
        }
        var have = AvailableVersions(name);
        var target = Path.GetFullPath(Path.Combine(FeaturesDir, name + ".yml"));
        if (have.Count > 0)
        {
            var fits = have.Where(h => range.Allows(h.Version)).OrderByDescending(h => h.Version).ToList();
            if (fits.Count == 0)
            {
                Report(ctx, node, Severity.Error, $"Feature {name} has no version that fits {range}.", fromPath, line,
                    $"Available versions: {string.Join(", ", have.Select(h => h.Version).OrderBy(v => v))}");
                return node;
            }
            (FixVersion Version, string Path) chosen;
            if (ctx.LockedVersions?.TryGetValue(name, out var locked) == true)
            {
                if (have.FirstOrDefault(h => h.Version == locked) is not { Path: not null } lockedFile)
                {
                    Report(ctx, node, Severity.Error, $"Feature {name} is locked at {locked}, but there is no file for that version.", fromPath, line,
                        $"Available versions: {string.Join(", ", have.Select(h => h.Version).OrderBy(v => v))}. Keep the old file as features/{name}@{locked}.yml, or move the lock:  gamey recipe bump <setup> {name}");
                    return node;
                }
                if (!range.Allows(locked))
                {
                    Report(ctx, node, Severity.Error, $"Feature {name} is locked at {locked}, which is outside the recipe's {range}.", fromPath, line,
                        "Change the 'version:' line of the recipe, or lock another version:  gamey recipe bump <setup> " + name);
                    return node;
                }
                chosen = lockedFile;
            }
            else chosen = ctx.Narrowed.TryGetValue(name, out var narrow) && fits.FirstOrDefault(f => f.Version == narrow) is { Path: not null } common ? common : fits[0];
            if (ctx.UsedFeatureVersions.TryGetValue(name, out var used))
            {
                used.Ranges.Add(range);
                if (used.Version != chosen.Version)
                {
                    if (range.Allows(used.Version)) chosen = fits.First(f => f.Version == used.Version);
                    else if (ctx.MayNarrow && ctx.LockedVersions?.ContainsKey(name) != true
                             && fits.FirstOrDefault(f => used.Ranges.All(r => r.Allows(f.Version))) is { Path: not null } all)
                    {
                        ctx.NarrowNext[name] = all.Version;   // an earlier request chose too new a version: resolve again with this one
                        return node;
                    }
                    else
                    {
                        var earlier = string.Join(" and as ", used.Ranges.Take(used.Ranges.Count - 1).Distinct());
                        Report(ctx, node, Severity.Error, $"Feature {name} is asked for as {earlier} and as {range}, which no single version fits ({used.Version} was chosen first).", fromPath, line,
                            "A setup uses one version of a feature; make the 'version:' lines agree.");
                        return node;
                    }
                }
            }
            else ctx.UsedFeatureVersions[name] = (chosen.Version, [range]);
            target = chosen.Path;
        }
        if (chain.Contains(target))
        {
            var loop = string.Join(" → ", chain.Concat([target]).Select(Path.GetFileNameWithoutExtension));
            Report(ctx, node, Severity.Error, $"These features use each other in a loop: {loop}", fromPath, line, "Remove one of the 'uses' lines so the chain ends.");
            return node;
        }
        if (!File.Exists(target))
        {
            var known = FeatureNames();
            Report(ctx, node, Severity.Error, $"There is no feature called '{name}'.", fromPath, line,
                (KeyHints.Suggest(name, known) is { } s ? $"Did you mean '{s}'? " : "") + $"Available features: {Join(known)}");
            return node;
        }

        var use = new UseRequest(options, fromPath, line);
        var fu = ctx.Res.Features.FirstOrDefault(f => f.Name == name);
        if (fu is null) ctx.Res.Features.Add(fu = new FeatureUse { Name = name });
        foreach (var o in options) if (!fu.Options.Contains(o)) fu.Options.Add(o);

        if (ctx.VisitedFeatures.TryGetValue(name, out var applied))
        {
            // Already included once: only switch on any extra options.
            node.File = target; node.Note = "already included";
            var again = new YamlStream();
            again.Load(new StringReader(File.ReadAllText(target)));
            if (again.Documents[0].RootNode is YamlMappingNode r) ApplyOptions(r, target, node, ctx, use, applied);
            return node;
        }
        ctx.VisitedFeatures[name] = new HashSet<string>();
        var child = Visit(File.ReadAllText(target), target, chain, ctx, KeyHints.Feature, use);
        child.Label = options.Count > 0 ? $"{name}  [{string.Join(", ", options)}]" : name;
        return child;
    }

    /// <summary>The versions a feature exists in: the current file and every "name@version.yml" next to it.</summary>
    public List<(FixVersion Version, string Path)> AvailableVersions(string name)
    {
        var all = new List<(FixVersion, string)>();
        var current = Path.GetFullPath(Path.Combine(FeaturesDir, name + ".yml"));
        if (File.Exists(current))
            all.Add((LoadMapping(current) is { } cur && FixVersion.TryParse(Scalar(cur, "version"), out var v) ? v : 1, current));
        if (Directory.Exists(FeaturesDir))
            foreach (var f in Directory.EnumerateFiles(FeaturesDir, name + "@*.yml"))
                if (FixVersion.TryParse(Path.GetFileNameWithoutExtension(f)[(name.Length + 1)..], out var o)) all.Add((o, Path.GetFullPath(f)));
        return all;
    }

    private IncludeNode UseRuntime(string name, YamlMappingNode m, string fromPath, int line, Ctx ctx)
    {
        var node = new IncludeNode { Label = name };
        var version = Scalar(m, "version");
        if (string.IsNullOrWhiteSpace(version))
        {
            Report(ctx, node, Severity.Error, $"'{name}' needs a version.", fromPath, line, "Add a line like:  version: \"3.0\"");
            return node;
        }
        var options = ParseOptions(m, name, node, fromPath, ctx);

        var file = Path.Combine(RuntimesDir, name + ".yml");
        node.Label = $"{name} {version}";
        if (!File.Exists(file))
        {
            var known = Names(RuntimesDir);
            Report(ctx, node, Severity.Warning, $"There is no runtime called '{name}'.", fromPath, line,
                (KeyHints.Suggest(name, known) is { } s ? $"Did you mean '{s}'? " : "") + $"Available runtimes: {Join(known)}");
            return node;
        }

        YamlMappingNode? doc;
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(File.ReadAllText(file)));
            doc = stream.Documents[0].RootNode as YamlMappingNode;
        }
        catch (Exception ex)
        {
            Report(ctx, node, Severity.Error, $"The runtime file for '{name}' can't be read: {ex.Message}", file, 1);
            return node;
        }

        var versions = doc is null ? null : Child(doc, "versions") as YamlMappingNode;
        var verNode = versions is null ? null : Child(versions, version!) as YamlMappingNode;
        if (verNode is null)
        {
            var known = versions is null ? "none" : string.Join(", ", versions.Children.Keys.Select(k => ((YamlScalarNode)k).Value));
            Report(ctx, node, Severity.Error, $"{name} has no version '{version}'.", fromPath, line, $"Available versions: {known}");
            return node;
        }

        var defined = Child(verNode, "options") as YamlMappingNode;
        foreach (var opt in options)
        {
            if (defined is null || Child(defined, opt) is not YamlMappingNode om)
            {
                var names = defined is null ? [] : defined.Children.Keys.Select(k => ((YamlScalarNode)k).Value ?? "").ToArray();
                Report(ctx, node, Severity.Error, $"'{opt}' is not an option of {name} {version}.", fromPath, line,
                    (KeyHints.Suggest(opt, names) is { } s ? $"Did you mean '{s}'? " : "") + $"Choose from: {string.Join(", ", names)}");
                continue;
            }
            var src = $"{file}#{opt}";
            if (Child(om, "environment") is YamlMappingNode env)
                foreach (var (ek, ev) in env.Children) Flatten(ev, $"environment.{((YamlScalarNode)ek).Value}", src, ctx, node);
            if (Child(om, "dlls") is { } dlls) Flatten(dlls, $"runtime.{name}.dlls", src, ctx, node);
        }

        node.Note = options.Count > 0 ? $"options: {string.Join(", ", options)}" : null;
        node.File = file;
        var fullRuntimeFile = Path.GetFullPath(file);
        if (!ctx.Res.Files.Contains(fullRuntimeFile)) ctx.Res.Files.Add(fullRuntimeFile);
        if (!ctx.Res.Runtimes.Any(r => r.Name == name && r.Version == version && r.Options.SequenceEqual(options)))
            ctx.Res.Runtimes.Add(new RuntimeUse { Name = name, Version = version!, Options = options });
        Set(ctx, new EffectiveEntry($"runtimes.{name}",
            [new SourcedValue(options.Count > 0 ? $"{version} ({string.Join(", ", options)})" : version!, fromPath, line)], false));
        return node;
    }

    private List<string> ParseOptions(YamlMappingNode m, string name, IncludeNode node, string fromPath, Ctx ctx)
    {
        var options = new List<string>();
        if (Child(m, "options") is not { } on) return options;
        if (on is YamlSequenceNode os)
            foreach (var c in os.Children)
            {
                if (c is YamlScalarNode { Value: { Length: > 0 } t }) options.Add(t);
                else Report(ctx, node, Severity.Error, "Each option is just a name.", fromPath, Line(c), "Example:\n    options:\n      - slim");
            }
        else Report(ctx, node, Severity.Error, "'options' must be a list.", fromPath, Line(on), "Write each option on its own line starting with  - ");
        return options;
    }

    /// <summary>Switches on the chosen options of a feature (each adds environment, DLL overrides, registry values, launch flags).</summary>
    private void ApplyOptions(YamlMappingNode root, string path, IncludeNode node, Ctx ctx, UseRequest use, HashSet<string> applied)
    {
        var defined = Child(root, "options") as YamlMappingNode;
        foreach (var opt in use.Options)
        {
            if (!applied.Add(opt)) continue;
            if (defined is null || Child(defined, opt) is not YamlMappingNode om)
            {
                var names = defined is null ? [] : defined.Children.Keys.Select(k => ((YamlScalarNode)k).Value ?? "").ToArray();
                Report(ctx, node, Severity.Error, $"'{opt}' is not an option of the feature '{Path.GetFileNameWithoutExtension(path)}'.", use.FromPath, use.Line,
                    (KeyHints.Suggest(opt, names) is { } s ? $"Did you mean '{s}'? " : "") + (names.Length == 0 ? "This feature has no options." : $"Choose from: {string.Join(", ", names)}"));
                continue;
            }
            var src = $"{path}#{opt}";
            foreach (var key in new[] { "environment", "dll_overrides", "registry", "launch" })
                if (Child(om, key) is { } v) Flatten(v, key, src, ctx, node);
            var feature = Path.GetFileNameWithoutExtension(path);
            if (Child(om, "scope") is { } sn && FixScope.Parse(sn, []) is { } scope)
                ctx.Scoped.Add(new ScopeUse($"option {feature}:{opt}", $"{feature}:{opt}", scope, path, Line(sn)));
        }
    }

    // ---------------------------------------------------------------- features: patches, needs, conflicts

    /// <summary>A feature may name check tests that prove it works. They must exist and be check tests.</summary>
    private void CollectTests(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "tests") is not { } tests) return;
        if (tests is not YamlSequenceNode seq)
        {
            Report(ctx, node, Severity.Error, "'tests' must be a list.", path, Line(tests), "Write it as:\n    tests:\n      - metal");
            return;
        }
        var dir = Path.Combine(_root, "tests");
        var known = Names(dir);
        foreach (var item in seq.Children)
        {
            if (item is not YamlScalarNode { Value: { Length: > 0 } id })
            {
                Report(ctx, node, Severity.Error, "Each test is just a name.", path, Line(item), "Example:\n    tests:\n      - metal");
                continue;
            }
            var file = Path.Combine(dir, id + ".yml");
            if (!File.Exists(file))
            {
                Report(ctx, node, Severity.Warning, $"There is no test called '{id}'.", path, Line(item),
                    (KeyHints.Suggest(id, known) is { } s ? $"Did you mean '{s}'? " : "") + $"Tests: {Join(known)}");
                continue;
            }
            bool isCheck;
            try { isCheck = Testing.TestDefinition.Parse(File.ReadAllText(file), file).IsCheck; }
            catch (Exception) { isCheck = false; }
            if (!isCheck) { Report(ctx, node, Severity.Warning, $"'{id}' is a comparison test; a feature can only list check tests.", path, Line(item), "Check tests have  type: check."); continue; }
            if (!ctx.Res.Tests.Contains(id)) ctx.Res.Tests.Add(id);
            var full = Path.GetFullPath(file);
            if (!ctx.Res.Files.Contains(full)) ctx.Res.Files.Add(full);
        }
    }

    /// <summary>Where problems with debug tags are reported (they are chosen per bottle or per run, not in a recipe file).</summary>
    public const string DebugTagsLabel = "debug tags";

    /// <summary>Every debug tag the features in this recipes folder offer, sorted by feature and tag.</summary>
    public IReadOnlyList<DebugTagInfo> DebugCatalog()
    {
        var list = new List<DebugTagInfo>();
        foreach (var name in FeatureNames())
        {
            if (LoadMapping(Path.Combine(FeaturesDir, name + ".yml")) is not { } root || Child(root, "debug") is not YamlMappingNode tags) continue;
            foreach (var (k, v) in tags.Children)
                if (k is YamlScalarNode { Value: { Length: > 0 } tag } && v is YamlMappingNode tm)
                    list.Add(new DebugTagInfo(name, tag, Scalar(tm, "kind") ?? "log", Scalar(tm, "description") ?? ""));
        }
        return list;
    }

    /// <summary>
    /// Every feature in this recipes folder with its version, scope and whether it fits a resolved recipe's game: what can be
    /// reused for a new game. Options with a scope of their own are listed under their feature.
    /// </summary>
    public IReadOnlyList<FeatureFit> FeatureFits(ResolveResult recipe)
    {
        var facts = new FixScope.RecipeFacts(recipe.GameProgram, recipe.GameEngine, recipe.GraphicsApi, recipe.Get("wine.sync"));
        var list = new List<FeatureFit>();
        foreach (var name in FeatureNames())
        {
            if (LoadMapping(Path.Combine(FeaturesDir, name + ".yml")) is not { } root) continue;
            var scope = Child(root, "scope") is { } sn ? FixScope.Parse(sn, []) : null;
            int? version = int.TryParse(Scalar(root, "version"), out var v) ? v : null;
            var used = recipe.Features.FirstOrDefault(f => f.Name == name);
            var options = new List<OptionFit>();
            if (Child(root, "options") is YamlMappingNode opts)
                foreach (var (k, o) in opts.Children)
                    if (k is YamlScalarNode { Value: { } on } && o is YamlMappingNode om && Child(om, "scope") is { } os && FixScope.Parse(os, []) is { } optScope)
                        options.Add(new OptionFit(on, optScope.Describe(), optScope.Mismatch(facts), used?.Options.Contains(on) == true));
            list.Add(new FeatureFit(name, version, scope?.Describe(), scope?.Mismatch(facts), used is not null, Scalar(root, "description") ?? "", options));
        }
        return list;
    }

    /// <summary>Finds a tag by "feature:tag" or by its short name; returns null and a message when it is unknown or ambiguous.</summary>
    public DebugTagInfo? FindDebugTag(string wanted, out string? problem)
    {
        problem = null;
        var all = DebugCatalog();
        var matches = wanted.Contains(':') ? all.Where(t => t.FullName == wanted).ToList() : all.Where(t => t.Tag == wanted).ToList();
        if (matches.Count == 1) return matches[0];
        problem = matches.Count > 1
            ? $"The debug tag '{wanted}' exists in several features: {string.Join(", ", matches.Select(m => m.FullName))}. Write the full name."
            : $"There is no debug tag '{wanted}'." + (KeyHints.Suggest(wanted, all.Select(t => wanted.Contains(':') ? t.FullName : t.Tag).ToArray()) is { } s ? $" Did you mean '{s}'?" : "") + "  (list them: gamey debug list)";
        return null;
    }

    private static YamlMappingNode? LoadMapping(string file)
    {
        try
        {
            var s = new YamlStream();
            s.Load(new StringReader(File.ReadAllText(file)));
            return s.Documents.Count > 0 ? s.Documents[0].RootNode as YamlMappingNode : null;
        }
        catch (Exception) { return null; }
    }

    private void ApplyDebugTags(IReadOnlyList<string> wantedTags, string rootPath, Ctx ctx)
    {
        var node = new IncludeNode { Label = DebugTagsLabel };
        foreach (var wanted in wantedTags.Distinct())
        {
            if (FindDebugTag(wanted, out var problem) is not { } tag) { Report(ctx, node, Severity.Error, problem!, DebugTagsLabel, 1); continue; }
            if (ctx.Res.DebugTags.Contains(tag.FullName)) continue;
            if (!ctx.VisitedFeatures.ContainsKey(tag.Feature))
            {
                // the bottle doesn't use this feature: bring it in (base settings and native libraries) for the tag
                var child = VisitUse(new YamlMappingNode { { "feature", tag.Feature } }, DebugTagsLabel, [Path.GetFullPath(rootPath)], ctx);
                child.Note = $"brought in by debug tag {tag.FullName}";
                node.Children.Add(child);
            }
            var file = Path.Combine(FeaturesDir, tag.Feature + ".yml");
            if (LoadMapping(file) is { } root && Child(root, "debug") is YamlMappingNode tags && Child(tags, tag.Tag) is YamlMappingNode tm)
            {
                var src = $"{Path.GetFullPath(file)}#debug:{tag.Tag}";
                foreach (var key in new[] { "environment", "dll_overrides", "launch" })
                    if (Child(tm, key) is { } v) Flatten(v, key, src, ctx, node);
                ctx.Res.DebugTags.Add(tag.FullName);
                node.Children.Add(new IncludeNode { Label = $"debug: {tag.FullName}", File = file, Note = tag.Kind });
            }
        }
        ctx.Res.Tree.Children.Add(node);
    }

    /// <summary>`debug:` – tags are a mapping name → { description, kind log|flag, environment / dll_overrides / launch }.</summary>
    private static void CheckDebugTags(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "debug") is not { } d) return;
        const string Example = "Write it as:\n    debug:\n      my-log:\n        description: What it logs\n        kind: log\n        environment:\n          MY_LOG: \"1\"";
        if (d is not YamlMappingNode tags) { Report(ctx, node, Severity.Error, "'debug' must be a list of named tags.", path, Line(d), Example); return; }
        foreach (var (k, v) in tags.Children)
        {
            var name = (k as YamlScalarNode)?.Value ?? "";
            if (!NativeName.IsMatch(name)) { Report(ctx, node, Severity.Error, $"'{name}' is not a usable name for a debug tag.", path, Line(k), "Use small letters, digits and dashes, e.g.  pipelines"); continue; }
            if (v is not YamlMappingNode tm) { Report(ctx, node, Severity.Error, $"Debug tag '{name}' needs a description and what it switches on.", path, Line(v), Example); continue; }
            CheckKeys(tm, "debug-tag", path, node, ctx);
            if (string.IsNullOrWhiteSpace(Scalar(tm, "description")))
                Report(ctx, node, Severity.Error, $"Debug tag '{name}' has no description.", path, Line(tm), "Say in one line what it logs or changes:  description: …");
            if (Scalar(tm, "kind") is { } kind && kind is not ("log" or "flag"))
                Report(ctx, node, Severity.Error, $"Debug tag '{name}': kind must be log (only observes) or flag (changes behaviour).", path, LineOf(tm, "kind"));
        }
    }

    /// <summary>Where problems with a bottle's own features are reported (they are not written in any recipe file).</summary>
    public const string BottleFeaturesLabel = "bottle.yml (extra_features)";

    private static readonly System.Text.RegularExpressions.Regex WindowsFileName = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,60}\.exe$");
    private static readonly System.Text.RegularExpressions.Regex WindowsFolder = new(@"^[Cc]:\\[A-Za-z0-9 _.()\\-]+$");
    private static readonly System.Text.RegularExpressions.Regex NativeName = new("^[a-z0-9][a-z0-9-]{0,39}$");

    /// <summary>`native:` – Mac libraries a feature carries as source text. Checked here, built by the bottle service.</summary>
    private static void CollectNatives(YamlMappingNode root, string feature, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "native") is not { } n) return;
        const string Example = "Write it as:\n    native:\n      - name: my-shim\n        arch: x86_64\n        source: |\n          #include <stdio.h>\n          …";
        if (n is not YamlSequenceNode seq) { Report(ctx, node, Severity.Error, "'native' must be a list.", path, Line(n), Example); return; }
        foreach (var item in seq.Children)
        {
            if (item is not YamlMappingNode m) { Report(ctx, node, Severity.Error, "Each entry under 'native' needs a name and a source.", path, Line(item), Example); continue; }
            CheckKeys(m, "native", path, node, ctx);
            var lib = new NativeLibrary
            {
                Name = Scalar(m, "name") ?? "", Feature = feature,
                Language = Scalar(m, "language") ?? "c", Output = Scalar(m, "output") ?? "dylib", Arch = Scalar(m, "arch") ?? "x86_64",
                Source = Scalar(m, "source") ?? "", File = Scalar(m, "file") ?? "", Install = Scalar(m, "install") ?? "",
            };
            if (lib.Output == "exe" && lib.File == "") lib.File = lib.Name + ".exe";
            var line = Line(item);
            if (!NativeName.IsMatch(lib.Name)) { Report(ctx, node, Severity.Error, $"'{lib.Name}' is not a usable name for a native library.", path, line, "Use small letters, digits and dashes, e.g.  name: d3dm-pso-shim"); continue; }
            if (lib.Language != "c") { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': only  language: c  is supported.", path, LineOf(m, "language")); continue; }
            if (lib.Output is not ("dylib" or "exe")) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': output must be dylib (a Mac library) or exe (a Windows program).", path, LineOf(m, "output")); continue; }
            if (lib.Output == "exe" && lib.Arch != "x86_64") { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': a Windows program (output: exe) is built for x86_64.", path, LineOf(m, "arch")); continue; }
            if (lib.Output == "exe" && !WindowsFileName.IsMatch(lib.File)) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': 'file' must be a plain file name ending in .exe.", path, LineOf(m, "file"), "e.g.  file: steam.exe"); continue; }
            if (lib.Install != "" && (lib.Output != "exe" || !WindowsFolder.IsMatch(lib.Install) || lib.Install.Contains(".."))) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': 'install' is a folder on C: for a Windows program (output: exe).", path, LineOf(m, "install"), "e.g.  install: C:\\windows\\system32"); continue; }
            if (lib.Output == "dylib" && lib.File != "") { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': 'file' only goes with  output: exe.", path, LineOf(m, "file")); continue; }
            if (lib.Arch is not ("x86_64" or "arm64")) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': arch must be x86_64 (Wine under Rosetta) or arm64.", path, LineOf(m, "arch")); continue; }
            if (string.IsNullOrWhiteSpace(lib.Source)) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}' has no source.", path, line, "Put the C source right here:\n    source: |\n      …"); continue; }
            if (LooksLikeFilePath(lib.Source.Trim())) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': 'source' must be the C code itself, not a file name.", path, LineOf(m, "source"), "Recipes are self-contained: paste the code as a block (source: |)."); continue; }
            if (ctx.Res.Natives.FirstOrDefault(x => x.Name == lib.Name) is { } other)
            {
                if (other.Sha256 != lib.Sha256)
                    Report(ctx, node, Severity.Error, $"Two different native libraries are called '{lib.Name}' (features '{other.Feature}' and '{feature}').", path, line, "Give one of them another name.");
                continue;
            }
            ctx.Res.Natives.Add(lib);
        }
    }

    private static readonly System.Text.RegularExpressions.Regex ApiName = new("^(dx9|dx10|dx11|dx12|vulkan|opengl)$");

    /// <summary>`game_engine:` and `graphics_api:` – what the recipe's game is, for checking scopes. The recipe that builds on another one wins.</summary>
    private static void CollectGameFacts(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        foreach (var (key, target) in new[] { ("game_engine", ctx.Res.GameEngine), ("graphics_api", ctx.Res.GraphicsApi) })
        {
            if (Child(root, key) is not { } n) continue;
            var values = n switch
            {
                YamlScalarNode { Value: { Length: > 0 } v } => [v],
                YamlSequenceNode q when q.Children.All(c => c is YamlScalarNode { Value.Length: > 0 }) => q.Children.Select(c => ((YamlScalarNode)c).Value!).ToList(),
                _ => (List<string>?)null,
            };
            if (values is null) { Report(ctx, node, Severity.Error, $"'{key}' is one name or a list of names.", path, Line(n), key == "graphics_api" ? "Write it as:  graphics_api: dx11" : "Write it as:  game_engine: unity"); continue; }
            if (key == "graphics_api" && values.FirstOrDefault(v => !ApiName.IsMatch(v)) is { } bad)
                Report(ctx, node, Severity.Warning, $"'{bad}' isn't a known graphics API.", path, Line(n), "Use dx9, dx10, dx11, dx12, vulkan or opengl.");
            target.Clear();
            target.AddRange(values);
        }
    }

    private static readonly System.Text.RegularExpressions.Regex BlockName = new(@"^[A-Za-z0-9_.-]{1,64}$");

    /// <summary>`shader_warmup:` – where a game keeps its shaders and which files tell its version. The recipe that builds on another one wins.</summary>
    private static void CollectShaderWarmup(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "shader_warmup") is not { } n) return;
        const string Example = "Write it as:\n    shader_warmup:\n      extractor: animestudio\n      game: ArknightsEndfield\n      data: Endfield_Data/StreamingAssets/VFS\n      version:\n        - Endfield_Data/StreamingAssets/VFS/*.blc\n      jobs: 8";
        if (n is not YamlMappingNode m) { Report(ctx, node, Severity.Error, "'shader_warmup' must be a block of settings.", path, Line(n), Example); return; }
        CheckKeys(m, "shader-warmup", path, node, ctx);
        var spec = new ShaderWarmupSpec { Extractor = Scalar(m, "extractor") ?? "animestudio", Game = Scalar(m, "game") ?? "", Data = (Scalar(m, "data") ?? "").Replace('\\', '/') };
        List<string> List(string key)
        {
            if (Child(m, key) is not { } v) return [];
            if (v is YamlSequenceNode seq && seq.Children.All(c => c is YamlScalarNode)) return seq.Children.Select(c => ((YamlScalarNode)c).Value ?? "").ToList();
            Report(ctx, node, Severity.Error, $"'shader_warmup.{key}' must be a list.", path, LineOf(m, key), $"Write it as:\n      {key}:\n        - first\n        - second");
            return [];
        }
        var ok = true;
        void Fail(string msg, string key, string? hint = null) { Report(ctx, node, Severity.Error, msg, path, LineOf(m, key), hint); ok = false; }
        if (Child(m, "tiers") is not null)
        {
            spec.Tiers = List("tiers");
            if (spec.Tiers.FirstOrDefault(t => t is not ("learned" or "common")) is { } tier) Fail($"shader_warmup.tiers: '{tier}' is not a tier.", "tiers", "Tiers are 'learned' (what you played, any DirectX 11 game) and 'common' (everything the game's shaders can draw; Unity games, read with an extractor).");
            if (spec.Tiers.Count == 0) Fail("shader_warmup.tiers can't be empty.", "tiers");
        }
        // 'learned' replays what play recorded and needs nothing from the game's files; 'common' reads the game's shader assets
        if (!spec.Tiers.Contains("common"))
        {
            if (Scalar(m, "jobs") is { } lj)
            {
                if (!int.TryParse(lj, out var j) || j is < 1 or > 16) Fail("shader_warmup.jobs must be a number from 1 to 16.", "jobs");
                else spec.Jobs = j;
            }
            spec.Blocks = List("blocks");
            spec.Version = List("version");
            spec.Data = spec.Data.Trim('/');
            if (ok) ctx.Res.ShaderWarmup = spec;
            return;
        }
        if (spec.Extractor != "animestudio") Fail($"shader_warmup.extractor '{spec.Extractor}' is not known. Only 'animestudio' (Unity games) exists.", "extractor");
        if (spec.Game.Length == 0) Fail("shader_warmup needs 'game': the name the extractor knows the game by, e.g. ArknightsEndfield.", "game");
        if (spec.Data.Length == 0 || spec.Data.StartsWith('/') || spec.Data.Split('/').Contains("..")) Fail("shader_warmup.data is the folder of the game's data blocks, relative to the game's install, e.g. Endfield_Data/StreamingAssets/VFS.", "data");
        spec.Blocks = List("blocks");
        if (spec.Blocks.FirstOrDefault(b => !BlockName.IsMatch(b)) is { } bad) Fail($"shader_warmup.blocks: '{bad}' is not a block name.", "blocks", "Block names are the folder names inside the data folder, e.g. 0CE8FA57.");
        spec.Version = List("version");
        if (spec.Version.Count == 0) Fail("shader_warmup needs 'version': files whose contents change when the game updates.", "version", "For example:\n      version:\n        - Endfield_Data/StreamingAssets/VFS/*.blc");
        else if (spec.Version.FirstOrDefault(v => v.StartsWith('/') || v.Replace('\\', '/').Split('/').Contains("..")) is { } outside) Fail($"shader_warmup.version: '{outside}' must stay inside the game's folder.", "version");
        if (Scalar(m, "jobs") is { } jobs)
        {
            if (!int.TryParse(jobs, out var j) || j is < 1 or > 16) Fail("shader_warmup.jobs must be a number from 1 to 16.", "jobs");
            else spec.Jobs = j;
        }
        spec.Data = spec.Data.Trim('/');
        if (ok) ctx.Res.ShaderWarmup = spec;
    }

    private static readonly System.Text.RegularExpressions.Regex WineDllName = new(@"^[A-Za-z0-9_.-]+\.(dll|exe|drv|sys)$");

    /// <summary>`wine_dlls:` – a Wine DLL under another name for the bottles using this feature. Checked here, linked by the bottle service.</summary>
    private static void CollectWineDlls(YamlMappingNode root, string feature, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "wine_dlls") is not { } n) return;
        const string Example = "Write it as:\n    wine_dlls:\n      - name: nvngx.dll\n        from: \"{engine}/lib/wine/x86_64-windows/nvngx-on-metalfx.dll\"\n        unix: \"{engine}/lib/external/libd3dshared.dylib\"";
        if (n is not YamlSequenceNode seq) { Report(ctx, node, Severity.Error, "'wine_dlls' must be a list.", path, Line(n), Example); return; }
        foreach (var item in seq.Children)
        {
            if (item is not YamlMappingNode m) { Report(ctx, node, Severity.Error, "Each entry under 'wine_dlls' needs a name and a from.", path, Line(item), Example); continue; }
            CheckKeys(m, "wine-dll", path, node, ctx);
            var dll = new WineDll { Name = Scalar(m, "name") ?? "", From = Scalar(m, "from") ?? "", Unix = Scalar(m, "unix"), Feature = feature };
            var line = Line(item);
            if (!WineDllName.IsMatch(dll.Name)) { Report(ctx, node, Severity.Error, $"'{dll.Name}' is not a usable DLL name.", path, line, "Give the file name Windows programs ask for, e.g.  name: nvngx.dll"); continue; }
            if (string.IsNullOrWhiteSpace(dll.From)) { Report(ctx, node, Severity.Error, $"Wine DLL '{dll.Name}' has no 'from'.", path, line, Example); continue; }
            if (ctx.Res.WineDlls.FirstOrDefault(x => string.Equals(x.Name, dll.Name, StringComparison.OrdinalIgnoreCase)) is { } other)
            {
                if (other.From != dll.From || other.Unix != dll.Unix)
                    Report(ctx, node, Severity.Error, $"Two features provide '{dll.Name}' differently ('{other.Feature}' and '{feature}').", path, line, "Use only one of them.");
                continue;
            }
            ctx.Res.WineDlls.Add(dll);
        }
    }

    private void CollectFeatureRequests(YamlMappingNode root, string feature, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "patches") is { } pn)
        {
            if (pn is not YamlSequenceNode ps)
                Report(ctx, node, Severity.Error, "'patches' must be a list.", path, Line(pn), "Write each patch as:   - patch: wine-mouselook");
            else
                foreach (var item in ps.Children)
                {
                    if (item is not YamlMappingNode pm || Scalar(pm, "patch") is not { Length: > 0 } name)
                    {
                        Report(ctx, node, Severity.Error, "Each patch needs a name.", path, Line(item), "Write it as:   - patch: wine-mouselook");
                        continue;
                    }
                    CheckKeys(pm, "patch-ref", path, node, ctx);
                    var child = new IncludeNode { Label = "patch: " + name, File = Path.Combine(PatchesDir, name + ".yml") };
                    node.Children.Add(child);
                    ctx.PatchRequests.Add(new PatchReq { Name = name, RequestedBy = $"feature '{feature}'", File = path, Line = Line(item), Node = child, BottleFeature = ctx.BottleFeature });
                }
        }
        foreach (var (key, list) in new[] { ("needs_engine", true), ("conflicts", false) })
            if (Child(root, key) is { } n)
            {
                if (n is not YamlSequenceNode seq) { Report(ctx, node, Severity.Error, $"'{key}' must be a list of names.", path, Line(n)); continue; }
                foreach (var c in seq.Children)
                {
                    if (c is not YamlScalarNode { Value: { Length: > 0 } v }) { Report(ctx, node, Severity.Error, $"Each entry under '{key}' is just a name.", path, Line(c)); continue; }
                    if (list) ctx.NeededCaps.Add((v, feature, path, Line(c)));
                    else ctx.Conflicts.Add((feature, v, path, Line(c)));
                }
            }
    }

    // ---------------------------------------------------------------- end of resolve: patches + engine

    private void Finish(Ctx ctx, IncludeNode rootNode)
    {
        var res = ctx.Res;
        var present = res.Features.Select(f => f.Name).ToHashSet();
        foreach (var c in ctx.Conflicts.Where(c => present.Contains(c.B)))
            Report(ctx, rootNode, Severity.Error, $"The feature '{c.A}' can't be used together with '{c.B}'.", c.File, c.Line, $"Remove one of them from 'uses'.");

        if (ctx.PatchRequests.Count > 0)
        {
            // The recipe's patches keep its order; a bottle's own features are taken by name, so the order in which
            // they were switched on doesn't change the engine (same patches ⇒ same build).
            var requests = ctx.PatchRequests.Where(r => r.BottleFeature is null)
                .Concat(ctx.PatchRequests.Where(r => r.BottleFeature is not null).OrderBy(r => r.BottleFeature, StringComparer.Ordinal));
            var (ordered, problems) = PatchSeries.Order(requests.Select(r => new PatchRequest(r.Name, r.RequestedBy)), PatchesDir);
            foreach (var pr in problems)
            {
                var req = ctx.PatchRequests.FirstOrDefault(r => r.Name == pr.PatchName) ?? ctx.PatchRequests[0];
                Report(ctx, req.Node, Severity.Error, pr.Message, req.File, req.Line, pr.Hint);
            }
            res.Patches.AddRange(ordered);
            foreach (var p in ordered.Where(p => p.Def.Scope is not null))
            {
                if (FixScope.FromObject(p.Def.Scope, []) is not { } scope) continue;
                var by = System.Text.RegularExpressions.Regex.Match(p.RequestedBy, "^feature '(.+)'$") is { Success: true } m ? m.Groups[1].Value : p.RequestedBy;
                ctx.Scoped.Add(new ScopeUse($"patch {p.Name}", by, scope, p.Def.FilePath, 1));
            }
            foreach (var p in ordered)
            {
                var f = Path.GetFullPath(p.Def.FilePath);
                if (!res.Files.Contains(f)) res.Files.Add(f);
                foreach (var req in ctx.PatchRequests.Where(r => r.Name == p.Name))
                    req.Node.Note = $"for {p.Def.Target} ({p.Def.License})";
            }
        }

        var choice = ctx.EngineChoice;
        var needsEngine = res.Patches.Count > 0 || ctx.NeededCaps.Count > 0;
        if (choice is null)
        {
            if (needsEngine && ctx.RootKind == KeyHints.Recipe)
            {
                var (file, line) = res.Patches.Count > 0 && ctx.PatchRequests.Count > 0
                    ? (ctx.PatchRequests[0].File, ctx.PatchRequests[0].Line) : (ctx.NeededCaps[0].File, ctx.NeededCaps[0].Line);
                Report(ctx, rootNode, Severity.Error, "These features need a specially built Wine, so the recipe must say which one.", file, line,
                    $"Add a line like:  engine: {Names(EnginesDir).FirstOrDefault() ?? "cx-wine-26.3"}   (available engines: {Join(Names(EnginesDir))})");
            }
            return;
        }

        var engineFile = Path.Combine(EnginesDir, choice.Value.Name + ".yml");
        var engineNode = new IncludeNode { Label = "engine: " + choice.Value.Name, File = engineFile };
        rootNode.Children.Add(engineNode);
        if (!File.Exists(engineFile))
        {
            var known = Names(EnginesDir);
            Report(ctx, engineNode, Severity.Error, $"There is no engine called '{choice.Value.Name}'.", choice.Value.File, choice.Value.Line,
                (KeyHints.Suggest(choice.Value.Name, known) is { } s ? $"Did you mean '{s}'? " : "") + $"Available engines: {Join(known)}");
            return;
        }

        EngineDefinition def;
        try { def = EngineDefinition.Load(engineFile); }
        catch (Exception ex)
        {
            Report(ctx, engineNode, Severity.Error, $"The engine file '{choice.Value.Name}' can't be read: {ex.Message}", engineFile, 1);
            return;
        }
        var fullEngine = Path.GetFullPath(engineFile);
        if (!res.Files.Contains(fullEngine)) res.Files.Add(fullEngine);

        var bad = false;
        foreach (var p in def.Validate())
        {
            Report(ctx, engineNode, p.IsError ? Severity.Error : Severity.Warning, $"Engine '{choice.Value.Name}': {p.Message}", engineFile, 1, p.Hint);
            bad |= p.IsError;
        }

        var provided = def.Provides.Concat(res.Patches.SelectMany(p => p.Def.Provides)).ToHashSet();
        foreach (var (cap, feature, file, line) in ctx.NeededCaps.Where(n => !provided.Contains(n.Cap)))
        {
            Report(ctx, engineNode, Severity.Error, $"The feature '{feature}' needs a Wine that can '{cap}', but the engine '{choice.Value.Name}' doesn't offer that.", file, line,
                provided.Count == 0 ? "Add a feature whose patch provides it, or choose another engine." : $"This engine offers: {string.Join(", ", provided.Order())}.");
            bad = true;
        }
        foreach (var p in res.Patches.Where(p => def.Base?.Id is not null && p.Def.Base != def.Base.Id))
        {
            var req = ctx.PatchRequests.FirstOrDefault(r => r.Name == p.Name);
            Report(ctx, engineNode, Severity.Error, $"The patch '{p.Name}' is made for '{p.Def.Base}', but the engine '{choice.Value.Name}' is based on '{def.Base!.Id}'.",
                req?.File ?? choice.Value.File, req?.Line ?? choice.Value.Line, "Use a patch for this Wine, or an engine with the matching base.");
            bad = true;
        }
        if (res.Diagnostics.Any(d => d.Severity == Severity.Error && ctx.PatchRequests.Any(r => r.Node.Problem == Severity.Error))) bad = true;

        res.Engine = choice.Value.Name;
        res.EngineDefinition = def;
        if (!bad)
        {
            res.EngineFingerprint = EngineFingerprint.Compute(def, res.Patches.Select(p => p.Def));
            engineNode.Note = $"build {EngineFingerprint.Short(res.EngineFingerprint)}";
        }

        Set(ctx, new EffectiveEntry("engine", [new SourcedValue(choice.Value.Name, choice.Value.File, choice.Value.Line)], false));
        if (res.EngineFingerprint is not null)
            Set(ctx, new EffectiveEntry("engine.build", [new SourcedValue(EngineFingerprint.Short(res.EngineFingerprint), engineFile, 1)], false));
        if (res.Patches.Count > 0)
            Set(ctx, new EffectiveEntry("engine.patches",
                res.Patches.Select(p =>
                {
                    var req = ctx.PatchRequests.FirstOrDefault(r => r.Name == p.Name);
                    return new SourcedValue(p.Name, req?.File ?? p.Def.FilePath, req?.Line ?? 1);
                }).ToList(), false));
    }

    // ---------------------------------------------------------------- checks

    private static void CheckBodyDetails(YamlMappingNode root, bool isFeature, string path, IncludeNode node, Ctx ctx)
    {
        foreach (var (key, place) in new[] { ("wine", "wine"), ("launch", "launch"), ("scripts", "scripts") })
            if (Child(root, key) is YamlMappingNode sub) CheckKeys(sub, place, path, node, ctx);

        if (Child(root, "wine") is YamlMappingNode wine)
        {
            CheckChoice(wine, "windows_version", KeyHints.WindowsVersions.Keys, path, node, ctx);
            CheckChoice(wine, "architecture", KeyHints.Architectures, path, node, ctx);
            CheckChoice(wine, "sync", KeyHints.SyncModes, path, node, ctx);
        }

        CheckDllOverrides(Child(root, "dll_overrides"), path, node, ctx);

        if (isFeature && Child(root, "options") is YamlMappingNode opts)
            foreach (var (_, o) in opts.Children)
                if (o is YamlMappingNode om)
                {
                    CheckKeys(om, "feature-option", path, node, ctx);
                    CheckDllOverrides(Child(om, "dll_overrides"), path, node, ctx);
                    if (Child(om, "launch") is YamlMappingNode ol) CheckKeys(ol, "launch", path, node, ctx);
                }

        if (Child(root, "setup") is YamlSequenceNode steps)
            foreach (var s in steps.Children)
            {
                if (s is not YamlMappingNode sm) { Report(ctx, node, Severity.Error, "Each setup step needs a name, like 'install: steam'.", path, Line(s)); continue; }
                CheckKeys(sm, "step", path, node, ctx);
                foreach (var unsupported in new[] { "install", "run" })
                    if (Child(sm, unsupported) is { } u)
                        Report(ctx, node, Severity.Error, $"'{unsupported}:' setup steps aren't supported yet: Gamey doesn't run them.", path, Line(u),
                            "Use a download step (url, sha256, as) and then  - install_from_file: <as>  with its arguments.");
                if (Scalar(sm, "install_from_file") is { } instFile)
                {
                    var argNode = Child(sm, "arguments");
                    var argList = argNode switch
                    {
                        YamlSequenceNode q => q.Children.OfType<YamlScalarNode>().Select(a => a.Value ?? "").ToList(),
                        YamlScalarNode { Value: { } v } => v.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList(),
                        _ => new List<string>()
                    };
                    if (instFile.Contains('/') || instFile.Contains(".."))
                        Report(ctx, node, Severity.Error, "'install_from_file' takes the name of a downloaded file, without folders.", path, Line(sm), "Download it first with a download step ('as:' is the name).");
                    else ctx.Res.Installs.Add(new InstallFileStep { File = instFile, Arguments = argList });
                }
                if (Child(sm, "download") is YamlMappingNode dl)
                {
                    CheckKeys(dl, "download-step", path, node, ctx);
                    if (Scalar(dl, "url") is null)
                        Report(ctx, node, Severity.Error, "A download step needs a 'url'.", path, Line(dl));
                    if (Scalar(dl, "sha256") is not { } sha || !System.Text.RegularExpressions.Regex.IsMatch(sha, "^[a-f0-9]{64}$"))
                        Report(ctx, node, Severity.Warning, "This download isn't pinned to a sha256, so Gamey can't tell if the file was swapped.", path, Line(dl),
                            "Add:  sha256: <64 hex characters>   (shasum -a 256 the-file)");
                    if (Scalar(dl, "as") is null)
                        Report(ctx, node, Severity.Error, "A download step needs 'as:' – the file name to save it under.", path, Line(dl));
                    else if (Scalar(dl, "as")!.Contains('/') || Scalar(dl, "as")!.Contains(".."))
                        Report(ctx, node, Severity.Error, "'as:' must be a plain file name, without folders.", path, Line(dl));
                    else if (Scalar(dl, "url") is { } dlUrl)
                        ctx.Res.Downloads.Add(new DownloadStep { Url = dlUrl, Sha256 = Scalar(dl, "sha256") ?? "", As = Scalar(dl, "as")! });
                }
                else if (Child(sm, "download") is { } bad)
                    Report(ctx, node, Severity.Error, "A download step needs url, sha256 and as.", path, Line(bad),
                        "Write it as:\n    - download:\n        url: https://…\n        sha256: …\n        as: Setup.exe");
            }

        if (Child(root, "scripts") is { } scriptsNode)
            Report(ctx, node, Severity.Error, "'scripts' isn't supported yet: Gamey doesn't run them.", path, Line(scriptsNode),
                "Remove it. Registry values go under 'registry:', files to fetch under 'setup: - download:'.");
    }


    /// <summary>One word with a slash or a file extension and no spaces/newlines: a path, not commands.</summary>
    public static bool LooksLikeFilePath(string text)
    {
        var t = text.Trim();
        if (t.Length == 0 || t.Any(char.IsWhiteSpace)) return false;
        return t.Contains('/') || Path.HasExtension(t);
    }

    private static void CheckDllOverrides(YamlNode? n, string path, IncludeNode node, Ctx ctx)
    {
        if (n is YamlMappingNode dll)
            foreach (var (k, v) in dll.Children)
                if (v is YamlScalarNode { Value: { } val } && !KeyHints.DllOverrideValues.Contains(val))
                    Report(ctx, node, Severity.Warning, $"'{val}' isn't a known way to handle {((YamlScalarNode)k).Value}.", path, Line(v),
                        $"Use one of: {string.Join(", ", KeyHints.DllOverrideValues)}");
    }

    private static void CheckChoice(YamlMappingNode map, string key, IEnumerable<string> allowed, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(map, key) is YamlScalarNode { Value: { } v } n && !allowed.Contains(v))
            Report(ctx, node, Severity.Warning, $"'{v}' isn't a known value for {key}.", path, Line(n), $"Use one of: {string.Join(", ", allowed)}");
    }

    private static void CheckRuntimeDetails(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "versions") is not YamlMappingNode versions) return;
        foreach (var (_, v) in versions.Children)
        {
            if (v is not YamlMappingNode vm) continue;
            CheckKeys(vm, "version", path, node, ctx);
            if (Child(vm, "download") is YamlMappingNode dl) CheckKeys(dl, "download", path, node, ctx);
            if (Child(vm, "options") is YamlMappingNode opts)
                foreach (var (_, o) in opts.Children)
                    if (o is YamlMappingNode om) CheckKeys(om, "option", path, node, ctx);
        }
    }

    /// <summary>Patch and engine files, opened on their own in the Studio, get the same checks the resolver applies when they are used.</summary>
    private void ValidateDefinition(string kind, string text, string path, IncludeNode node, Ctx ctx)
    {
        IEnumerable<DefinitionProblem> problems;
        try
        {
            problems = kind switch
            {
                KeyHints.Patch => PatchDefinition.Parse(text, path).Validate(),
                KeyHints.Test => Testing.TestDefinition.Parse(text, path).Validate(),
                KeyHints.Game => Games.GameDefinition.Parse(text, path).Validate(_root),
                _ => EngineDefinition.Parse(text, path).Validate(),
            };
        }
        catch (Exception ex)
        {
            Report(ctx, node, Severity.Error, $"This {kind} file can't be understood: {ex.Message}", path, 1);
            return;
        }
        foreach (var p in problems) Report(ctx, node, p.IsError ? Severity.Error : Severity.Warning, p.Message, path, 1, p.Hint);

        var root = new YamlStream();
        root.Load(new StringReader(text));
        if (root.Documents[0].RootNode is not YamlMappingNode m) return;
        if (kind == KeyHints.Patch && Child(m, "source") is YamlMappingNode src) CheckKeys(src, "patch-source", path, node, ctx);
        if (kind == KeyHints.Game && Child(m, "installs") is YamlSequenceNode installs)
            foreach (var i in installs.Children) if (i is YamlMappingNode im) CheckKeys(im, "game-install", path, node, ctx);
        if (kind == KeyHints.Test)
        {
            if (Child(m, "checks") is YamlSequenceNode checks)
                foreach (var x in checks.Children) if (x is YamlMappingNode cm) CheckKeys(cm, "test-check", path, node, ctx);
            if (Child(m, "input") is YamlMappingNode inp) CheckKeys(inp, "test-input", path, node, ctx);
            if (Child(m, "arms") is YamlSequenceNode arms)
                foreach (var a in arms.Children) if (a is YamlMappingNode am) CheckKeys(am, "test-arm", path, node, ctx);
            if (Child(m, "metrics") is YamlSequenceNode metrics)
                foreach (var x in metrics.Children) if (x is YamlMappingNode mm) CheckKeys(mm, "test-metric", path, node, ctx);
        }
        if (kind == KeyHints.Engine)
        {
            if (Child(m, "base") is YamlMappingNode b) CheckKeys(b, "engine-base", path, node, ctx);
            if (Child(m, "build") is YamlSequenceNode steps)
                foreach (var s in steps.Children) if (s is YamlMappingNode sm) CheckKeys(sm, "build-step", path, node, ctx);
            if (Child(m, "dependencies") is YamlSequenceNode deps)
                foreach (var d in deps.Children)
                {
                    if (d is not YamlMappingNode dm) continue;
                    CheckKeys(dm, "dependency", path, node, ctx);
                    if (Child(dm, "steps") is YamlSequenceNode dsteps)
                        foreach (var s in dsteps.Children) if (s is YamlMappingNode sm) CheckKeys(sm, "build-step", path, node, ctx);
                }
        }
    }

    private static void CheckKeys(YamlMappingNode map, string place, string file, IncludeNode node, Ctx ctx)
    {
        var allowed = KeyHints.Allowed[place];
        var legacyPlace = place.StartsWith('@') ? "@top" : place;
        foreach (var (k, _) in map.Children)
        {
            var key = (k as YamlScalarNode)?.Value ?? "";
            var line = Line(k);
            if (allowed.Contains(key)) continue;
            if (KeyHints.Renamed.TryGetValue((legacyPlace, key), out var renamed))
                Report(ctx, node, Severity.Warning, $"'{key}' has been renamed to '{renamed}'.", file, line, $"Change '{key}' to '{renamed}'.");
            else
                Report(ctx, node, Severity.Warning, $"Unknown setting '{key}'.", file, line,
                    KeyHints.Suggest(key, allowed) is { } s ? $"Did you mean '{s}'?" : $"Settings allowed here: {string.Join(", ", allowed)}");
        }
    }

    // ---------------------------------------------------------------- merging

    private static void Flatten(YamlNode value, string path, string file, Ctx ctx, IncludeNode node)
    {
        if (path == "registry") { FlattenRegistry(value, file, ctx, node); return; }
        if (path == "files") { FlattenFiles(value, file, ctx, node); return; }
        if (path == "processes") { FlattenProcesses(value, file, ctx, node); return; }
        switch (value)
        {
            case YamlMappingNode map:
                foreach (var (k, v) in map.Children) Flatten(v, $"{path}.{((YamlScalarNode)k).Value}", file, ctx, node);
                break;
            case YamlSequenceNode seq:
                AddList(ctx, path, seq.Children.Select(c => new SourcedValue(Render(c), file, Line(c))).ToList());
                break;
            case YamlScalarNode s:
                if (IsAppending(path)) AddList(ctx, path, [new SourcedValue(s.Value ?? "", file, Line(s))]);
                else Set(ctx, new EffectiveEntry(path, [new SourcedValue(s.Value ?? "", file, Line(s))], false));
                break;
        }
    }

    private static bool IsAppending(string path) => path.StartsWith("scripts.") || path == "setup" || path == "launch.arguments" || EffectiveEntry.JoinedPaths.Contains(path);

    private static void AddList(Ctx ctx, string path, List<SourcedValue> items)
    {
        var append = IsAppending(path);
        if (append && ctx.Merged.TryGetValue(path, out var old)) items.InsertRange(0, old.Values);
        Set(ctx, new EffectiveEntry(path, items, append));
    }

    private static readonly System.Text.RegularExpressions.Regex ProgramFileName = new(@"^[A-Za-z0-9][A-Za-z0-9 ._()-]{0,80}\.exe$");
    private static readonly System.Text.RegularExpressions.Regex WindowsAbsolutePath = new(@"^[A-Za-z]:\\[^;""]+$");

    private static string QuoteArgument(string s) => s.Length == 0 || s.Contains(' ') ? "\"" + s + "\"" : s;

    /// <summary>
    /// processes: program file name → { wrap, wrap_args }. Each entry becomes one WINE_WRAP_PROGRAM_&lt;NAME&gt; setting
    /// (<c>Game.exe=&lt;wrapper&gt; &lt;args&gt;</c>) that the engine patch wine-kernelbase-wrap-game-program reads, so merging, {game_program},
    /// "recipe overrides feature" and `recipe inspect` work like for any other setting.
    /// </summary>
    private static void FlattenProcesses(YamlNode value, string file, Ctx ctx, IncludeNode node)
    {
        const string Example = "Example:\n    processes:\n      Game.exe:\n        wrap: C:\\windows\\system32\\wrapper.exe\n        wrap_args: [--flag, value]";
        if (value is not YamlMappingNode programs)
        {
            Report(ctx, node, Severity.Error, "'processes' must map a program's file name to what to do with it.", file, Line(value), Example);
            return;
        }
        foreach (var (k, v) in programs.Children)
        {
            var program = ((YamlScalarNode)k).Value ?? "";
            if (!ProgramFileName.IsMatch(program.Replace(GameProgramWord, "game.exe")))
            {
                Report(ctx, node, Severity.Error, $"'{program}' is not a program file name.", file, Line(k), "Use the file name, like  PetitPlanet.exe  (or {game_program}).");
                continue;
            }
            if (v is not YamlMappingNode body)
            {
                Report(ctx, node, Severity.Error, $"'{program}' needs  wrap:  and optionally  wrap_args:.", file, Line(v), Example);
                continue;
            }
            string? wrap = null;
            var args = new List<string>();
            var ok = true;
            foreach (var (bk, bv) in body.Children)
            {
                switch (((YamlScalarNode)bk).Value)
                {
                    case "wrap" when bv is YamlScalarNode { Value: { Length: > 0 } w }: wrap = w; break;
                    case "wrap_args" when bv is YamlSequenceNode seq && seq.Children.All(c => c is YamlScalarNode):
                        args.AddRange(seq.Children.Select(c => ((YamlScalarNode)c).Value ?? ""));
                        break;
                    default:
                        Report(ctx, node, Severity.Error, $"'{program}': '{((YamlScalarNode)bk).Value}' is not understood here (or has the wrong shape).", file, Line(bk),
                            "Use  wrap: <Windows path>  and  wrap_args: [list of arguments].");
                        ok = false;
                        break;
                }
            }
            if (!ok) continue;
            if (wrap is null || !WindowsAbsolutePath.IsMatch(wrap))
            {
                Report(ctx, node, Severity.Error, $"'{program}' needs  wrap:  with the wrapper's full Windows path.", file, Line(v), Example);
                continue;
            }
            if (args.Any(a => a.Contains(';') || a.Contains('"')))
            {
                Report(ctx, node, Severity.Error, $"'{program}': wrap_args can't contain ';' or '\"' (the engine patch separates entries with ';').", file, Line(v));
                continue;
            }
            var name = "WINE_WRAP_PROGRAM_" + System.Text.RegularExpressions.Regex.Replace(program.ToUpperInvariant(), "[^A-Z0-9]+", "_").Trim('_');
            var command = QuoteArgument(wrap) + string.Concat(args.Select(a => " " + QuoteArgument(a)));
            Set(ctx, new EffectiveEntry("environment." + name, [new SourcedValue($"{program}={command}", file, Line(v))], false));
        }
    }

    /// <summary>files: a mapping of destination path → text content. Stored as files.PATH (the path may contain dots).</summary>
    private static void FlattenFiles(YamlNode value, string file, Ctx ctx, IncludeNode node)
    {
        if (value is not YamlMappingNode paths)
        {
            Report(ctx, node, Severity.Error, "'files' must map a path to the text of the file.", file, Line(value),
                "Example:\n    files:\n      \"{prefix}/drive_c/dxvk.conf\": |\n        d3d9.maxFrameLatency = 1");
            return;
        }
        foreach (var (k, v) in paths.Children)
        {
            var path = ((YamlScalarNode)k).Value ?? "";
            if (v is not YamlScalarNode text)
            {
                Report(ctx, node, Severity.Error, $"The file '{path}' needs its text, written as a block (|).", file, Line(v));
                continue;
            }
            Set(ctx, new EffectiveEntry("files." + path, [new SourcedValue(text.Value ?? "", file, Line(text))], false));
        }
    }

    /// <summary>registry: a mapping of registry key → { value name: text }. Stored as registry[KEY].NAME.</summary>
    private static void FlattenRegistry(YamlNode value, string file, Ctx ctx, IncludeNode node)
    {
        if (value is not YamlMappingNode keys)
        {
            Report(ctx, node, Severity.Error, "'registry' must list registry keys.", file, Line(value),
                "Example:\n    registry:\n      HKCU\\Software\\Wine\\Mac Driver:\n        RetinaMode: \"Y\"");
            return;
        }
        foreach (var (k, v) in keys.Children)
        {
            var key = ((YamlScalarNode)k).Value ?? "";
            if (v is not YamlMappingNode values)
            {
                Report(ctx, node, Severity.Error, $"Under '{key}' list the values to set, like  RetinaMode: \"Y\"", file, Line(v));
                continue;
            }
            foreach (var (nk, nv) in values.Children)
            {
                var name = ((YamlScalarNode)nk).Value;
                if (nv is YamlMappingNode typed)
                {
                    foreach (var tk in typed.Children.Keys.OfType<YamlScalarNode>().Where(t => t.Value != "dword"))
                        Report(ctx, node, Severity.Error, $"'{tk.Value}' isn't a known registry value type.", file, Line(tk),
                            (KeyHints.Suggest(tk.Value ?? "", ["dword"]) is { } sg ? $"Did you mean '{sg}'? " : "") + "Write a number as  { dword: 2 }");
                    if (Scalar(typed, "dword") is not { } num) continue;
                    if (!Gamey.Core.Bottles.RegistryValue.TryParseNumber(num, out var n))
                    {
                        Report(ctx, node, Severity.Error, $"'{num}' isn't a valid number for {name}.", file, Line(typed), "A dword is a whole number from 0 to 4294967295, like 2 or 0x10.");
                        continue;
                    }
                    Set(ctx, new EffectiveEntry($"registry[{key}].{name}", [new SourcedValue(n.ToString(System.Globalization.CultureInfo.InvariantCulture), file, Line(typed), "dword")], false));
                    continue;
                }
                if (nv is not YamlScalarNode s)
                {
                    Report(ctx, node, Severity.Error, $"The value '{name}' must be text, or a number like  {{ dword: 2 }}.", file, Line(nv));
                    continue;
                }
                if (s.Style == YamlDotNet.Core.ScalarStyle.Plain && Gamey.Core.Bottles.RegistryValue.TryParseNumber(s.Value, out _))
                {
                    Report(ctx, node, Severity.Error, $"'{name}: {s.Value}' could be text or a number – say which.", file, Line(s),
                        $"For a number write  {name}: {{ dword: {s.Value} }}\nFor text write  {name}: \"{s.Value}\"");
                    continue;
                }
                Set(ctx, new EffectiveEntry($"registry[{key}].{name}", [new SourcedValue(s.Value ?? "", file, Line(s))], false));
            }
        }
    }

    /// <summary>Single-pair mappings read like a sentence: "install steam", "run scripts/x.sh".</summary>
    private static string Render(YamlNode n) => n switch
    {
        YamlScalarNode s => s.Value ?? "",
        YamlSequenceNode q => string.Join(", ", q.Children.Select(Render)),
        YamlMappingNode { Children.Count: 1 } m => $"{Render(m.Children.Keys.First())} {Render(m.Children.Values.First())}",
        YamlMappingNode m => string.Join(", ", m.Children.Select(p => $"{Render(p.Key)}: {Render(p.Value)}")),
        _ => ""
    };

    private static void Set(Ctx ctx, EffectiveEntry e)
    {
        if (!ctx.Merged.ContainsKey(e.Path)) ctx.Order.Add(e.Path);
        ctx.Merged[e.Path] = e;
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Feature names; an older variant "name@1.yml" is the same feature, not another one.</summary>
    private string[] FeatureNames() => Names(FeaturesDir).Where(n => !n.Contains('@')).ToArray();

    private static string[] Names(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.yml").Select(f => Path.GetFileNameWithoutExtension(f)!).Order().ToArray() : [];

    private static string Join(string[] names) => names.Length == 0 ? "none" : string.Join(", ", names);

    private static YamlNode? Child(YamlMappingNode m, string key) =>
        m.Children.TryGetValue(new YamlScalarNode(key), out var n) ? n : null;

    private static string? Scalar(YamlMappingNode m, string key) => (Child(m, key) as YamlScalarNode)?.Value;

    private static int LineOf(YamlMappingNode m, string key) => Child(m, key) is { } n ? Line(n) : 1;

    private static int Line(YamlNode n) => (int)n.Start.Line;

    private static void Report(Ctx ctx, IncludeNode node, Severity sev, string msg, string? file, int line, string? hint = null)
    {
        ctx.Res.Diagnostics.Add(new Diagnostic(sev, msg, file, line, hint));
        if (node.Problem is null || sev > node.Problem) node.Problem = sev;
    }
}
