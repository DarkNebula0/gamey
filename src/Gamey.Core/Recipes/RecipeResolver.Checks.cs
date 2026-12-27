using Gamey.Core.Engines;
using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>Checks of what is written in a file: keys, values, definitions.</summary>
public sealed partial class RecipeResolver
{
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
}
