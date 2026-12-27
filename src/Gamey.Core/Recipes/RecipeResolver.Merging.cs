using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>Merging settings into one list, with where each value came from.</summary>
public sealed partial class RecipeResolver
{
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
}
